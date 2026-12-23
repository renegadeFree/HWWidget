using System;
using System.Globalization;
using System.Runtime.InteropServices;
using HWWidgetNext.Models;
using Microsoft.Win32;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Carico CPU da <c>GetSystemTimes</c>, nome e clock nominale dal registro,
/// clock corrente da <c>CallNtPowerInformation(ProcessorInformation)</c>.
/// Nessun WMI, nessun accesso COM: solo letture kernel32/powrprof/registro.
/// </summary>
public sealed class CpuSampler : IDisposable
{
    private const string CpuKeyPath = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const uint ProcessorInformationLevel = 11;
    private const string DefaultName = "CPU";
    private const double FallbackMaxMhz = 1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("powrprof.dll", SetLastError = false)]
    private static extern uint CallNtPowerInformation(uint informationLevel, IntPtr inputBuffer,
        uint inputBufferLength, IntPtr outputBuffer, uint outputBufferLength);

    private static readonly int ClockStructSize = Marshal.SizeOf<ProcessorPowerInformation>();

    private readonly string _name;
    private readonly double _registryMhz;
    private readonly int _clockSlots;
    private IntPtr _clockBuffer;
    private double _powerMaxMhz;
    private double _currentMhz;
    private bool _primed;
    private long _idle;
    private long _kernel;
    private long _user;

    public CpuSampler()
    {
        _name = ReadCpuName();
        _registryMhz = ReadRegistryMhz();
        _currentMhz = _registryMhz;
        _clockSlots = Math.Max(1, Environment.ProcessorCount);
        try
        {
            _clockBuffer = Marshal.AllocHGlobal(checked(_clockSlots * ClockStructSize));
            ReadCurrentClock();
        }
        catch
        {
            _clockBuffer = IntPtr.Zero;
        }

        if (_currentMhz <= 0) _currentMhz = _registryMhz > 0 ? _registryMhz : FallbackMaxMhz;
    }

    public string Name => _name;

    /// <summary>Clock massimo/nominale da registro (fallback: MaxMhz di CallNtPowerInformation).</summary>
    public double MaxMhz
    {
        get
        {
            if (_registryMhz > 0) return _registryMhz;
            if (_powerMaxMhz > 0) return _powerMaxMhz;
            return FallbackMaxMhz;
        }
    }

    /// <summary>Legge il carico differenziale e il clock corrente; al primo giro usage = 0.</summary>
    public CpuMetrics Sample()
    {
        double usage = 0;
        if (!_primed)
        {
            _primed = GetSystemTimes(out _idle, out _kernel, out _user);
        }
        else if (GetSystemTimes(out long idle, out long kernel, out long user))
        {
            long dIdle = idle - _idle;
            long dKernel = kernel - _kernel;
            long dUser = user - _user;
            if (dIdle >= 0 && dKernel >= 0 && dUser >= 0)
            {
                _idle = idle;
                _kernel = kernel;
                _user = user;
                long total = dKernel + dUser; // il tempo kernel include l'idle
                if (total > 0)
                    usage = Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
            }
        }

        ReadCurrentClock();
        double current = _currentMhz;
        if (!(current is >= 50 and <= 20000)) current = _registryMhz > 0 ? _registryMhz : MaxMhz;
        return new CpuMetrics(usage, current, MaxMhz, _name, Array.Empty<CoreLoad>());
    }

    private void ReadCurrentClock()
    {
        if (_clockBuffer == IntPtr.Zero) return;
        uint bytes = checked((uint)(_clockSlots * ClockStructSize));
        uint status = CallNtPowerInformation(ProcessorInformationLevel, IntPtr.Zero, 0, _clockBuffer, bytes);
        if (status != 0) return;

        double sum = 0;
        int count = 0;
        uint maxFromPower = 0;
        for (int i = 0; i < _clockSlots; i++)
        {
            var info = Marshal.PtrToStructure<ProcessorPowerInformation>(_clockBuffer + i * ClockStructSize);
            if (info.CurrentMhz > 0)
            {
                sum += info.CurrentMhz;
                count++;
            }

            if (info.MaxMhz > maxFromPower) maxFromPower = info.MaxMhz;
        }

        if (maxFromPower > 0) _powerMaxMhz = maxFromPower;
        if (count > 0)
        {
            double average = sum / count;
            if (average is >= 50 and <= 20000) _currentMhz = average;
        }
    }

    private static string ReadCpuName()
    {
        try
        {
            string? raw = Registry.GetValue($@"HKEY_LOCAL_MACHINE\{CpuKeyPath}", "ProcessorNameString", null) as string;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string clean = raw.Replace('\0', ' ').Trim();
                if (clean.Length > 0) return clean;
            }
        }
        catch
        {
        }

        return DefaultName;
    }

    private static double ReadRegistryMhz()
    {
        foreach (string valueName in new[] { "~MHz", "MaxClockSpeed" })
        {
            try
            {
                object? value = Registry.GetValue($@"HKEY_LOCAL_MACHINE\{CpuKeyPath}", valueName, null);
                double mhz = value switch
                {
                    int i => i,
                    uint u => u,
                    long l => l,
                    string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) => d,
                    _ => 0,
                };
                if (mhz is >= 50 and <= 20000) return mhz;
            }
            catch
            {
            }
        }

        return 0;
    }

    public void Dispose()
    {
        IntPtr buffer = _clockBuffer;
        _clockBuffer = IntPtr.Zero;
        if (buffer != IntPtr.Zero)
        {
            try { Marshal.FreeHGlobal(buffer); } catch { }
        }
    }
}
