using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Throughput dell'adattatore attivo da <c>GetIfTable2</c>: una syscall, contatori a 64 bit
/// (IPv4+IPv6), link speed inclusa. Lettura a offset fissi della riga nativa (1352 byte):
/// niente marshalling dell'intera <c>MIB_IF_ROW2</c> a ogni tick.
/// </summary>
public sealed class NetworkSampler
{
    private const double StickyThresholdBytesPerSecond = 256 * 1024;
    private const double MinSampleSeconds = 0.15;
    private const int MaxRows = 4096;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Alias;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 257)] public string Description;
        public uint PhysicalAddressLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PhysicalAddress;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public byte[] PermanentPhysicalAddress;
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetIfTable2(out IntPtr table);

    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern void FreeMibTable(IntPtr table);

    private static readonly int OffLuid = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.InterfaceLuid)).ToInt32();
    private static readonly int OffAlias = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Alias)).ToInt32();
    private static readonly int OffDesc = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Description)).ToInt32();
    private static readonly int OffType = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.Type)).ToInt32();
    private static readonly int OffTunnel = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.TunnelType)).ToInt32();
    private static readonly int OffOper = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.OperStatus)).ToInt32();
    private static readonly int OffMedia = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.MediaConnectState)).ToInt32();
    private static readonly int OffLink = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.ReceiveLinkSpeed)).ToInt32();
    private static readonly int OffIn = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.InOctets)).ToInt32();
    private static readonly int OffOut = Marshal.OffsetOf<MibIfRow2>(nameof(MibIfRow2.OutOctets)).ToInt32();
    private static readonly int RowBytes = Marshal.SizeOf<MibIfRow2>();

    /// <summary>Dimensione attesa della riga nativa su x64: 1352 byte (verificata dai test).</summary>
    public static int RowSize => RowBytes;

    private readonly struct Row
    {
        public Row(ulong luid, string alias, string description, ulong rx, ulong tx, ulong link, bool physical)
        {
            Luid = luid;
            Alias = alias;
            Description = description;
            Rx = rx;
            Tx = tx;
            Link = link;
            Physical = physical;
        }

        public ulong Luid { get; }
        public string Alias { get; }
        public string Description { get; }
        public ulong Rx { get; }
        public ulong Tx { get; }
        public ulong Link { get; }
        public bool Physical { get; }
    }

    private readonly struct RateRow
    {
        public RateRow(Row row, double down, double up)
        {
            Row = row;
            Down = down;
            Up = up;
        }

        public Row Row { get; }
        public double Down { get; }
        public double Up { get; }
        public double Total => Down + Up;
    }

    private readonly Dictionary<ulong, (ulong Rx, ulong Tx)> _prev = new();
    private readonly List<RateRow> _rates = new(8);
    private long _t0 = Stopwatch.GetTimestamp();
    private ulong _chosen;
    private NetworkMetrics _last = NetworkMetrics.Empty;

    public NetworkMetrics Sample(bool includeInterfaces = false)
    {
        List<Row> rows;
        try { rows = ReadRows(); }
        catch { rows = new List<Row>(0); }

        long now = Stopwatch.GetTimestamp();
        double dt = (now - _t0) / (double)Stopwatch.Frequency;

        if (rows.Count == 0)
        {
            _prev.Clear();
            _last = NetworkMetrics.Empty;
            return _last;
        }

        if (_prev.Count == 0)
        {
            // prima lettura: nessun tasso finché non c'è un intervallo; registra la baseline
            _last = Build(rows, baseline: true, dt: 0, includeInterfaces);
            SavePrev(rows);
            _t0 = now;
            return _last;
        }

        if (dt >= MinSampleSeconds)
        {
            _last = Build(rows, baseline: false, dt, includeInterfaces);
            SavePrev(rows);
            _t0 = now;
            return _last;
        }

        // chiamata ravvicinata: evita picchi da divisore minuscolo, aggiorna solo la lista interfacce
        _last = _last with
        {
            Interfaces = includeInterfaces ? BuildInterfaces(rows) : Array.Empty<NetworkInterfaceInfo>(),
        };
        return _last;
    }

    private NetworkMetrics Build(List<Row> rows, bool baseline, double dt, bool includeInterfaces)
    {
        _rates.Clear();
        for (int i = 0; i < rows.Count; i++)
        {
            Row r = rows[i];
            double down = 0;
            double up = 0;
            if (!baseline && dt > 0 && _prev.TryGetValue(r.Luid, out var previous))
            {
                if (r.Rx >= previous.Rx) down = (r.Rx - previous.Rx) / dt;
                if (r.Tx >= previous.Tx) up = (r.Tx - previous.Tx) / dt;
            }

            _rates.Add(new RateRow(r, down, up));
        }

        // prima le NIC fisiche; gli adattatori virtuali solo se non ce ne sono (macchine virtuali)
        bool anyPhysical = false;
        for (int i = 0; i < _rates.Count; i++)
        {
            if (_rates[i].Row.Physical)
            {
                anyPhysical = true;
                break;
            }
        }

        int best = -1;
        double bestTotal = -1;
        for (int i = 0; i < _rates.Count; i++)
        {
            if (anyPhysical && !_rates[i].Row.Physical) continue;
            if (best < 0 || _rates[i].Total > bestTotal)
            {
                best = i;
                bestTotal = _rates[i].Total;
            }
        }

        if (best < 0) return NetworkMetrics.Empty;

        if (_rates[best].Total == 0)
        {
            // idle: preferisce il link dichiarato più veloce
            int fastest = -1;
            ulong fastestLink = 0;
            for (int i = 0; i < _rates.Count; i++)
            {
                if (anyPhysical && !_rates[i].Row.Physical) continue;
                if (fastest < 0 || _rates[i].Row.Link > fastestLink)
                {
                    fastest = i;
                    fastestLink = _rates[i].Row.Link;
                }
            }

            if (fastest >= 0) best = fastest;
        }

        // sticky: non saltare tra adattatori per traffico di fondo
        if (_chosen != 0 && _rates[best].Row.Luid != _chosen &&
            _rates[best].Total < StickyThresholdBytesPerSecond)
        {
            for (int i = 0; i < _rates.Count; i++)
            {
                if (anyPhysical && !_rates[i].Row.Physical) continue;
                if (_rates[i].Row.Luid != _chosen) continue;
                best = i;
                break;
            }
        }

        RateRow chosen = _rates[best];
        _chosen = chosen.Row.Luid;
        string name = chosen.Row.Alias.Length > 0
            ? chosen.Row.Alias
            : chosen.Row.Description.Length > 0 ? chosen.Row.Description : "n/d";

        return new NetworkMetrics(
            chosen.Down,
            chosen.Up,
            chosen.Row.Link,
            name,
            chosen.Row.Description,
            includeInterfaces ? BuildInterfaces(rows) : Array.Empty<NetworkInterfaceInfo>());
    }

    private static NetworkInterfaceInfo[] BuildInterfaces(List<Row> rows)
    {
        var result = new NetworkInterfaceInfo[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            Row r = rows[i];
            result[i] = new NetworkInterfaceInfo(r.Alias, r.Description, r.Link, r.Physical);
        }

        return result;
    }

    private void SavePrev(List<Row> rows)
    {
        _prev.Clear();
        for (int i = 0; i < rows.Count; i++)
            _prev[rows[i].Luid] = (rows[i].Rx, rows[i].Tx);
    }

    private static List<Row> ReadRows()
    {
        var rows = new List<Row>(8);
        if (GetIfTable2(out IntPtr table) != 0 || table == IntPtr.Zero) return rows;
        try
        {
            uint count = (uint)Marshal.ReadInt32(table);
            if (count == 0 || count > MaxRows) return rows;
            int rowSize = RowBytes;
            for (uint i = 0; i < count; i++)
            {
                IntPtr row = table + 8 + checked((int)(i * (uint)rowSize));
                if (Marshal.ReadInt32(row + OffOper) != 1) continue;   // IfOperStatusUp
                if (Marshal.ReadInt32(row + OffMedia) != 1) continue;  // MediaConnectStateConnected
                if (Marshal.ReadInt32(row + OffType) == 24) continue;  // loopback
                if (Marshal.ReadInt32(row + OffTunnel) != 0) continue; // tunnel

                string alias = Marshal.PtrToStringUni(row + OffAlias) ?? "";
                string desc = Marshal.PtrToStringUni(row + OffDesc) ?? "";
                if (alias.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) continue;
                if (IsFilterDriver(alias) || IsFilterDriver(desc)) continue;

                ulong luid = (ulong)Marshal.ReadInt64(row + OffLuid);
                ulong rx = (ulong)Marshal.ReadInt64(row + OffIn);
                ulong tx = (ulong)Marshal.ReadInt64(row + OffOut);
                ulong link = (ulong)Marshal.ReadInt64(row + OffLink);
                bool physical = !IsVirtual(alias) && !IsVirtual(desc);
                rows.Add(new Row(luid, alias, desc, rx, tx, link, physical));
            }
        }
        finally
        {
            FreeMibTable(table);
        }

        return rows;
    }

    private static bool IsFilterDriver(string value) =>
        value.Contains("WFP", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("LightWeight Filter", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("QoS Packet Scheduler", StringComparison.OrdinalIgnoreCase) ||
        // NDIS lightweight filter che rispecchiano il traffico della NIC vera
        // (es. "TP-Link ...-Native WiFi Filter Driver-0000"): non sono adattatori fisici.
        value.Contains("Filter Driver", StringComparison.OrdinalIgnoreCase);

    private static bool IsVirtual(string value) =>
        value.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Npcap", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("WireGuard", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("Wintun", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("TAP-", StringComparison.OrdinalIgnoreCase) ||
        value.Contains("VPN", StringComparison.OrdinalIgnoreCase);
}
