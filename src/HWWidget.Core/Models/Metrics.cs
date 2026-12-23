using System;
using System.Collections.Generic;

namespace HWWidgetNext.Models;

public sealed record CoreLoad(string Name, double Percent);
public sealed record EngineLoad(string Name, double Percent);
public sealed record VolumeInfo(string Name, double TotalGb, double FreeGb);
public sealed record NetworkInterfaceInfo(string Alias, string Description, double LinkBitsPerSecond, bool IsPhysical);

/// <summary>CPU: percentuale da GetSystemTimes, clock corrente (CallNtPowerInformation) e massimo/nominale da registro.</summary>
public sealed record CpuMetrics(
    double UsagePercent,
    double CurrentMhz,
    double MaxMhz,
    string Name,
    IReadOnlyList<CoreLoad> Cores)
{
    public static CpuMetrics Empty { get; } = new(0, 0, 0, "CPU", Array.Empty<CoreLoad>());
}

/// <summary>GPU via NVML (device 0) + engine PDH; <c>Engines</c> è popolato solo con DetailKind.GpuEngines.</summary>
public sealed record GpuMetrics(
    bool Available,
    string Name,
    double UsagePercent,
    double MemoryUtilizationPercent,
    double VramUsedGb,
    double VramTotalGb,
    double TemperatureC,
    double PowerW,
    double PowerLimitW,
    double ClockMhz,
    int DeviceCount,
    IReadOnlyList<EngineLoad> Engines)
{
    public static GpuMetrics Empty { get; } = new(false, "", 0, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<EngineLoad>());
}

/// <summary>RAM: usata/totale in GiB; <c>SpeedText</c> da SMBIOS ("6000 MT/s" oppure intervallo), vuoto se ignoto.</summary>
public sealed record RamMetrics(double UsedGb, double TotalGb, double UsagePercent, string SpeedText)
{
    public static RamMetrics Empty { get; } = new(0, 0, 0, "");
}

/// <summary>Disco: byte/s da PDH; <c>Volumes</c> è popolato solo con DetailKind.Volumes (cache 5 s).</summary>
public sealed record DiskMetrics(
    bool Available,
    double ReadBytesPerSecond,
    double WriteBytesPerSecond,
    IReadOnlyList<VolumeInfo> Volumes)
{
    public static DiskMetrics Empty { get; } = new(false, 0, 0, Array.Empty<VolumeInfo>());
}

/// <summary>
/// Rete: byte/s dell'adattatore attivo; <c>AdapterName</c> è l'alias leggibile
/// (es. "Wi-Fi"), <c>AdapterDescription</c> la descrizione del driver;
/// <c>Interfaces</c> è popolato solo con DetailKind.Network.
/// </summary>
public sealed record NetworkMetrics(
    double DownBytesPerSecond,
    double UpBytesPerSecond,
    double LinkBitsPerSecond,
    string AdapterName,
    string AdapterDescription,
    IReadOnlyList<NetworkInterfaceInfo> Interfaces)
{
    public static NetworkMetrics Empty { get; } = new(0, 0, 0, "n/d", "", Array.Empty<NetworkInterfaceInfo>());
}

/// <summary>Fotografia immutabile pubblicata dal sampler; la UI non tocca mai gli oggetti nativi.</summary>
public sealed record SensorSnapshot(
    DateTime CapturedUtc,
    CpuMetrics Cpu,
    GpuMetrics Gpu,
    RamMetrics Ram,
    DiskMetrics Disk,
    NetworkMetrics Network,
    AiSnapshot Ai)
{
    public static SensorSnapshot Empty(DateTime utc) => new(
        utc, CpuMetrics.Empty, GpuMetrics.Empty, RamMetrics.Empty, DiskMetrics.Empty, NetworkMetrics.Empty, AiSnapshot.Empty);
}

/// <summary>Dettagli pesanti campionati solo su richiesta (unione dei popup aperti); assenti ⇒ liste vuote.</summary>
[Flags]
public enum DetailKind
{
    None = 0,
    CpuCores = 1,
    GpuEngines = 2,
    Volumes = 4,
    Network = 8,
}
