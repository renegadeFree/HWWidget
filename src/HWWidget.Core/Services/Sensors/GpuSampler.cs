using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Metriche GPU via NVML, caricata con <c>NativeLibrary.TryLoad</c> SOLO da percorsi
/// assoluti di sistema (<c>%SystemRoot%\System32\nvml.dll</c> e, come fallback,
/// <c>%ProgramFiles%\NVIDIA Corporation\NVSMI\nvml.dll</c>). Nessun <c>DllImport("nvml.dll")</c>:
/// il caricamento per nome potrebbe risolvere una DLL dalla directory corrente.
/// Se NVML non è disponibile il sampler restituisce <see cref="GpuMetrics.Empty"/>.
/// </summary>
public sealed class GpuSampler : IDisposable
{
    private const int NameBufferSize = 96;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ShutdownDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetCountDelegate(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetHandleDelegate(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetNameDelegate(IntPtr device, IntPtr name, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetUtilizationDelegate(IntPtr device, out NvmlUtilization utilization);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetMemoryDelegate(IntPtr device, out NvmlMemory memory);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPowerDelegate(IntPtr device, out uint milliwatts);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetTemperatureDelegate(IntPtr device, int sensorType, out uint celsius);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetClockDelegate(IntPtr device, int clockType, out uint mhz);

    private static readonly string[] CandidatePaths = BuildCandidatePaths();

    private NvmlApi? _api;
    private IntPtr _device;
    private bool _available;
    private string _name = "";
    private int _deviceCount;
    private double _utilization;
    private double _memoryUtilization;
    private double _vramUsedGb;
    private double _vramTotalGb;
    private double _powerW;
    private double _powerLimitW;
    private double _temperatureC;
    private double _clockMhz;

    public bool Available => _available;
    public string Name => _name;
    public int DeviceCount => _deviceCount;

    /// <summary>Percorsi assoluti ammessi (solo quelli sotto System32 / Program Files).</summary>
    public static IReadOnlyList<string> LibraryPaths => CandidatePaths;

    /// <summary>Carica NVML e apre il device <paramref name="index"/>; false se assente/non utilizzabile.</summary>
    public bool Open(int index = 0)
    {
        if (_available) return true;
        if (index < 0) return false;

        foreach (string path in CandidatePaths)
        {
            NvmlApi? api = null;
            try
            {
                api = NvmlApi.TryLoad(path);
                if (api == null) continue;
                if (!api.Initialize()) { api.Dispose(); continue; }
                if (api.GetCount(out uint count) != 0 || count == 0) { api.Dispose(); continue; }
                if ((uint)index >= count) { api.Dispose(); continue; }
                if (api.GetHandle((uint)index, out IntPtr device) != 0 || device == IntPtr.Zero)
                {
                    api.Dispose();
                    continue;
                }

                string name = ReadName(api, device);
                uint limitMw = 0;
                if (api.GetPowerLimit(device, out limitMw) != 0) limitMw = 0;

                _api = api;
                _device = device;
                _deviceCount = (int)Math.Min(count, (uint)int.MaxValue);
                _name = name.Length > 0 ? name : "GPU";
                _powerLimitW = limitMw / 1000.0;
                _available = true;
                return true;
            }
            catch
            {
                try { api?.Dispose(); } catch { }
            }
        }

        return false;
    }

    /// <summary>Campiona le metriche base; <c>Engines</c> viene popolato dal servizio solo su richiesta.</summary>
    public GpuMetrics Sample()
    {
        NvmlApi? api = _api;
        if (!_available || api == null || _device == IntPtr.Zero) return GpuMetrics.Empty;

        try
        {
            if (api.GetUtilization(_device, out NvmlUtilization utilization) == 0)
            {
                _utilization = Math.Clamp(utilization.Gpu, 0, 100);
                _memoryUtilization = Math.Clamp(utilization.Memory, 0, 100);
            }

            if (api.GetMemory(_device, out NvmlMemory memory) == 0 && memory.Total > 0)
            {
                _vramUsedGb = memory.Used / 1073741824.0;
                _vramTotalGb = memory.Total / 1073741824.0;
            }

            if (api.GetPower(_device, out uint milliwatts) == 0)
                _powerW = milliwatts / 1000.0;
            if (api.GetTemperature(_device, 0, out uint celsius) == 0)
                _temperatureC = celsius;
            if (api.GetClock(_device, 0, out uint mhz) == 0)
                _clockMhz = mhz;
        }
        catch
        {
            // valori precedenti mantenuti: un errore transitorio non deve azzerare la card
        }

        return new GpuMetrics(
            true,
            _name,
            _utilization,
            _memoryUtilization,
            _vramUsedGb,
            _vramTotalGb,
            _temperatureC,
            _powerW,
            _powerLimitW,
            _clockMhz,
            _deviceCount,
            Array.Empty<EngineLoad>());
    }

    public void Dispose()
    {
        NvmlApi? api = _api;
        _api = null;
        _device = IntPtr.Zero;
        _available = false;
        _deviceCount = 0;
        if (api != null)
        {
            try { api.Dispose(); } catch { }
        }
    }

    private static string ReadName(NvmlApi api, IntPtr device)
    {
        IntPtr buffer = Marshal.AllocHGlobal(NameBufferSize);
        try
        {
            for (int i = 0; i < NameBufferSize; i++) Marshal.WriteByte(buffer, i, 0);
            if (api.GetName(device, buffer, NameBufferSize) != 0) return "";
            var bytes = new byte[NameBufferSize];
            Marshal.Copy(buffer, bytes, 0, NameBufferSize);
            int length = Array.IndexOf(bytes, (byte)0);
            if (length < 0) length = NameBufferSize;
            return Encoding.ASCII.GetString(bytes, 0, length).Trim();
        }
        catch
        {
            return "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string[] BuildCandidatePaths()
    {
        var paths = new List<string>(2);
        try
        {
            string systemRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? "";
            string systemDir = !string.IsNullOrWhiteSpace(systemRoot)
                ? Path.Combine(systemRoot, "System32")
                : Environment.SystemDirectory;
            if (!string.IsNullOrWhiteSpace(systemDir))
            {
                string candidate = Path.GetFullPath(Path.Combine(systemDir, "nvml.dll"));
                if (Path.IsPathFullyQualified(candidate)) paths.Add(candidate);
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                string candidate = Path.GetFullPath(
                    Path.Combine(programFiles, "NVIDIA Corporation", "NVSMI", "nvml.dll"));
                if (Path.IsPathFullyQualified(candidate) &&
                    !string.Equals(candidate, paths.Count > 0 ? paths[0] : "", StringComparison.OrdinalIgnoreCase))
                    paths.Add(candidate);
            }
        }
        catch
        {
        }

        return paths.ToArray();
    }

    private static bool TryBind<T>(IntPtr library, string export, out T? function) where T : Delegate
    {
        function = null;
        if (!NativeLibrary.TryGetExport(library, export, out IntPtr address) || address == IntPtr.Zero) return false;
        try
        {
            function = Marshal.GetDelegateForFunctionPointer<T>(address);
            return true;
        }
        catch
        {
            function = null;
            return false;
        }
    }

    /// <summary>Handle + delegate NVML legati alla singola libreria caricata; il Dispose fa Shutdown e Free.</summary>
    private sealed class NvmlApi : IDisposable
    {
        private IntPtr _library;
        private bool _initialized;

        private InitDelegate? _init;
        private ShutdownDelegate? _shutdown;
        private GetCountDelegate? _getCount;
        private GetHandleDelegate? _getHandle;
        private GetNameDelegate? _getName;
        private GetUtilizationDelegate? _getUtilization;
        private GetMemoryDelegate? _getMemory;
        private GetPowerDelegate? _getPower;
        private GetPowerDelegate? _getPowerLimit;
        private GetTemperatureDelegate? _getTemperature;
        private GetClockDelegate? _getClock;

        public static NvmlApi? TryLoad(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path)) return null;
            if (!NativeLibrary.TryLoad(path, typeof(GpuSampler).Assembly, DllImportSearchPath.System32,
                    out IntPtr library) || library == IntPtr.Zero)
                return null;

            var api = new NvmlApi { _library = library };
            try
            {
                if (!TryBind(library, "nvmlInit_v2", out InitDelegate? init) || init == null ||
                    !TryBind(library, "nvmlShutdown", out ShutdownDelegate? shutdown) || shutdown == null ||
                    !TryBind(library, "nvmlDeviceGetCount_v2", out GetCountDelegate? getCount) || getCount == null ||
                    !TryBind(library, "nvmlDeviceGetHandleByIndex_v2", out GetHandleDelegate? getHandle) || getHandle == null ||
                    !TryBind(library, "nvmlDeviceGetName", out GetNameDelegate? getName) || getName == null ||
                    !TryBind(library, "nvmlDeviceGetUtilizationRates", out GetUtilizationDelegate? getUtilization) || getUtilization == null ||
                    !TryBind(library, "nvmlDeviceGetMemoryInfo", out GetMemoryDelegate? getMemory) || getMemory == null ||
                    !TryBind(library, "nvmlDeviceGetPowerUsage", out GetPowerDelegate? getPower) || getPower == null ||
                    !TryBind(library, "nvmlDeviceGetEnforcedPowerLimit", out GetPowerDelegate? getPowerLimit) || getPowerLimit == null ||
                    !TryBind(library, "nvmlDeviceGetTemperature", out GetTemperatureDelegate? getTemperature) || getTemperature == null ||
                    !TryBind(library, "nvmlDeviceGetClockInfo", out GetClockDelegate? getClock) || getClock == null)
                {
                    api.Dispose();
                    return null;
                }

                api._init = init;
                api._shutdown = shutdown;
                api._getCount = getCount;
                api._getHandle = getHandle;
                api._getName = getName;
                api._getUtilization = getUtilization;
                api._getMemory = getMemory;
                api._getPower = getPower;
                api._getPowerLimit = getPowerLimit;
                api._getTemperature = getTemperature;
                api._getClock = getClock;
                return api;
            }
            catch
            {
                api.Dispose();
                return null;
            }
        }

        public bool Initialize()
        {
            if (_init == null || _initialized) return _initialized;
            int result = _init();
            if (result != 0) return false;
            _initialized = true;
            return true;
        }

        public int GetCount(out uint count)
        {
            if (_getCount == null) { count = 0; return -1; }
            return _getCount(out count);
        }

        public int GetHandle(uint index, out IntPtr device)
        {
            if (_getHandle == null) { device = IntPtr.Zero; return -1; }
            return _getHandle(index, out device);
        }

        public int GetName(IntPtr device, IntPtr name, uint length)
            => _getName?.Invoke(device, name, length) ?? -1;

        public int GetUtilization(IntPtr device, out NvmlUtilization utilization)
        {
            if (_getUtilization == null) { utilization = default; return -1; }
            return _getUtilization(device, out utilization);
        }

        public int GetMemory(IntPtr device, out NvmlMemory memory)
        {
            if (_getMemory == null) { memory = default; return -1; }
            return _getMemory(device, out memory);
        }

        public int GetPower(IntPtr device, out uint milliwatts)
        {
            if (_getPower == null) { milliwatts = 0; return -1; }
            return _getPower(device, out milliwatts);
        }

        public int GetPowerLimit(IntPtr device, out uint milliwatts)
        {
            if (_getPowerLimit == null) { milliwatts = 0; return -1; }
            return _getPowerLimit(device, out milliwatts);
        }

        public int GetTemperature(IntPtr device, int sensorType, out uint celsius)
        {
            if (_getTemperature == null) { celsius = 0; return -1; }
            return _getTemperature(device, sensorType, out celsius);
        }

        public int GetClock(IntPtr device, int clockType, out uint mhz)
        {
            if (_getClock == null) { mhz = 0; return -1; }
            return _getClock(device, clockType, out mhz);
        }

        public void Dispose()
        {
            if (_initialized)
            {
                _initialized = false;
                try { _shutdown?.Invoke(); } catch { }
            }

            IntPtr library = _library;
            _library = IntPtr.Zero;
            if (library != IntPtr.Zero)
            {
                try { NativeLibrary.Free(library); } catch { }
            }
        }
    }
}
