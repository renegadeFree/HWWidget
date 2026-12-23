using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Throughput disco da PDH (<c>\PhysicalDisk(_Total)\Disk Read/Write Bytes/sec</c>).
/// Le capacità dei volumi si leggono con <see cref="DriveInfo"/> SOLO quando il dettaglio
/// <see cref="DetailKind.Volumes"/> è richiesto, con cache di 5 secondi.
/// </summary>
public sealed class DiskSampler : IDisposable
{
    private const string ReadCounter = @"\PhysicalDisk(_Total)\Disk Read Bytes/sec";
    private const string WriteCounter = @"\PhysicalDisk(_Total)\Disk Write Bytes/sec";
    private const double BytesPerGb = 1073741824.0;
    private const double VolumeCacheSeconds = 5.0;

    private PdhQuery? _query;
    private bool _available;
    private double _readBytesPerSecond;
    private double _writeBytesPerSecond;
    private VolumeInfo[] _volumes = Array.Empty<VolumeInfo>();
    private long _volumesStamp;
    private bool _volumesValid;

    public DiskSampler()
    {
        try
        {
            _query = PdhQuery.TryOpen(ReadCounter, WriteCounter);
            _available = _query != null;
        }
        catch
        {
            _available = false;
        }
    }

    public bool Available => _available;

    /// <summary>
    /// Campiona lettura/scrittura; se <paramref name="includeVolumes"/> è true restituisce
    /// (con cache 5 s) i volumi fissi locali, altrimenti una lista vuota senza toccare DriveInfo.
    /// </summary>
    public DiskMetrics Sample(bool includeVolumes = false)
    {
        PdhQuery? query = _query;
        if (_available && query != null)
        {
            try
            {
                if (query.Collect())
                {
                    if (PdhQuery.TryReadValue(query.Counter(0), out double read))
                        _readBytesPerSecond = read > 0 && double.IsFinite(read) ? read : 0;
                    if (PdhQuery.TryReadValue(query.Counter(1), out double write))
                        _writeBytesPerSecond = write > 0 && double.IsFinite(write) ? write : 0;
                }
            }
            catch
            {
            }
        }

        IReadOnlyList<VolumeInfo> volumes = includeVolumes
            ? ReadVolumesCached()
            : Array.Empty<VolumeInfo>();

        return new DiskMetrics(
            _available,
            _available ? _readBytesPerSecond : 0,
            _available ? _writeBytesPerSecond : 0,
            volumes);
    }

    private VolumeInfo[] ReadVolumesCached()
    {
        long now = Stopwatch.GetTimestamp();
        if (_volumesValid && (now - _volumesStamp) / (double)Stopwatch.Frequency < VolumeCacheSeconds)
            return _volumes;

        List<VolumeInfo> volumes = new(4);
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                    double totalGb = drive.TotalSize / BytesPerGb;
                    double freeGb = drive.AvailableFreeSpace / BytesPerGb;
                    if (totalGb > 0)
                        volumes.Add(new VolumeInfo(drive.Name.TrimEnd('\\'), totalGb, freeGb));
                }
                catch
                {
                    // un volume rimosso o non pronto non deve interrompere gli altri
                }
            }

            volumes.Sort(static (a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            _volumes = volumes.ToArray();
        }
        catch
        {
            _volumes = Array.Empty<VolumeInfo>();
        }

        _volumesStamp = now;
        _volumesValid = true;
        return _volumes;
    }

    public void Dispose()
    {
        PdhQuery? query = _query;
        _query = null;
        _available = false;
        if (query != null)
        {
            try { query.Dispose(); } catch { }
        }
    }
}
