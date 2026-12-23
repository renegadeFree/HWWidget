using System;
using System.Runtime.InteropServices;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>RAM da <c>GlobalMemoryStatusEx</c>; velocità da SMBIOS (letta una volta sola).</summary>
public sealed class RamSampler
{
    private const double BytesPerGb = 1073741824.0;

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    private readonly string _speedText;

    public RamSampler()
    {
        string speed = "";
        try { speed = SmbiosParser.ReadMemorySpeedText(); } catch { }
        _speedText = speed;
    }

    public string SpeedText => _speedText;

    public RamMetrics Sample()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
            return RamMetrics.Empty with { SpeedText = _speedText };

        double totalGb = status.TotalPhys / BytesPerGb;
        double usedGb = (status.TotalPhys - status.AvailPhys) / BytesPerGb;
        double pct = Math.Clamp(usedGb * 100.0 / totalGb, 0, 100);
        return new RamMetrics(usedGb, totalGb, pct, _speedText);
    }
}
