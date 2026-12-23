using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services.Sensors;

namespace HWWidgetNext.Tests;

/// <summary>Test dei sensori nativi e del servizio di campionamento (nessuna rete, nessuna scrittura registro).</summary>
public static class SensorTests
{
    public static void Run()
    {
        SmbiosParserTests();
        CpuAndRamTests();
        DiskAndNetworkTests();
        GpuTests();
        SensorServiceTests();
    }

    // ------------------------------------------------------------------ SMBIOS (offline)

    private static void SmbiosParserTests()
    {
        byte[] dummy = AddStrings(new byte[] { 0, 4, 0, 0 });

        // configured 6000 su un modulo, fallback a Speed 4800 sull'altro → intervallo
        byte[] range = BuildRawSmbios(
            dummy,
            MemoryDevice(speed: 4800, configured: 6000, locator: "DIMM A"),
            MemoryDevice(speed: 4800, configured: 0, locator: "DIMM B"));
        Check.Equal("4800–6000 MT/s", SmbiosParser.MemorySpeedText(range), "SMBIOS: configured + fallback Speed");

        // entrambi configured 6000: valore unico
        byte[] same = BuildRawSmbios(
            MemoryDevice(speed: 4800, configured: 6000, locator: "DIMM 0"),
            MemoryDevice(speed: 4800, configured: 6000, locator: "DIMM 1"));
        Check.Equal("6000 MT/s", SmbiosParser.MemorySpeedText(same), "SMBIOS: due moduli uguali");

        // solo Speed (configured assente/0)
        byte[] fallback = BuildRawSmbios(MemoryDevice(speed: 5600, configured: 0));
        Check.Equal("5600 MT/s", SmbiosParser.MemorySpeedText(fallback), "SMBIOS: fallback su Speed");

        // nessun modulo / modulo con velocità sconosciuta
        Check.Equal("", SmbiosParser.MemorySpeedText(BuildRawSmbios(dummy)), "SMBIOS: nessun tipo 17");
        Check.Equal("", SmbiosParser.MemorySpeedText(BuildRawSmbios(MemoryDevice(0xFFFF, 0xFFFF))),
            "SMBIOS: velocità 0xFFFF ignorata");
        Check.Equal("", SmbiosParser.MemorySpeedText(new byte[] { 1, 2, 3 }), "SMBIOS: blocco troppo corto");
        Check.Equal("", SmbiosParser.MemorySpeedTextFromTable(Array.Empty<byte>()), "SMBIOS: tabella vuota");

        // parsing diretto delle sole strutture (senza header RawSMBIOSData)
        byte[] table = same.AsSpan(8).ToArray();
        Check.Equal("6000 MT/s", SmbiosParser.MemorySpeedTextFromTable(table), "SMBIOS: parser tabella nuda");

        string real = SmbiosParser.ReadMemorySpeedText();
        Console.WriteLine($"  [smbios] velocità RAM reale: '{real}'");
        Check.That(real.EndsWith("MT/s", StringComparison.Ordinal), "SMBIOS: velocità RAM non letta dal firmware");
        int mhz = LeadingInt(real);
        Check.That(mhz is >= 2000 and <= 10000, $"SMBIOS: velocità RAM implausibile ({mhz} MT/s)");
    }

    private static byte[] MemoryDevice(ushort speed, ushort configured, string? locator = null)
    {
        const int length = 0x28;
        var formatted = new byte[length];
        formatted[0] = 17;                 // Memory Device
        formatted[1] = length;
        formatted[2] = 0;                  // handle
        formatted[3] = 0;
        formatted[0x10] = 1;               // Device Locator → stringa 1
        formatted[0x15] = (byte)(speed & 0xFF);       // Speed (WORD @ 0x15)
        formatted[0x16] = (byte)(speed >> 8);
        formatted[0x20] = (byte)(configured & 0xFF);  // Configured Memory Clock Speed (WORD @ 0x20)
        formatted[0x21] = (byte)(configured >> 8);
        return AddStrings(formatted, locator == null ? Array.Empty<string>() : new[] { locator });
    }

    private static byte[] AddStrings(byte[] formatted, params string[] strings)
    {
        using var stream = new MemoryStream();
        stream.Write(formatted, 0, formatted.Length);
        if (strings.Length == 0)
        {
            stream.WriteByte(0);
            stream.WriteByte(0);
        }
        else
        {
            foreach (string text in strings)
            {
                byte[] bytes = Encoding.ASCII.GetBytes(text);
                stream.Write(bytes, 0, bytes.Length);
                stream.WriteByte(0);
            }

            stream.WriteByte(0);
        }

        return stream.ToArray();
    }

    private static byte[] BuildRawSmbios(params byte[][] structures)
    {
        var table = new List<byte>();
        foreach (byte[] structure in structures) table.AddRange(structure);
        var raw = new byte[8 + table.Count];
        raw[0] = 0;              // Used20CallingMethod
        raw[1] = 3;              // SMBIOS major
        raw[2] = 2;              // SMBIOS minor
        raw[3] = 0;              // DMI revision
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(4, 4), table.Count);
        table.CopyTo(raw, 8);
        return raw;
    }

    private static int LeadingInt(string text)
    {
        var digits = new StringBuilder();
        foreach (char c in text)
        {
            if (!char.IsDigit(c)) break;
            digits.Append(c);
        }

        return int.TryParse(digits.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : 0;
    }

    // ------------------------------------------------------------------ CPU / RAM reali

    private static void CpuAndRamTests()
    {
        var cpu = new CpuSampler();
        try
        {
            CpuMetrics first = cpu.Sample();
            Thread.Sleep(260);
            CpuMetrics m = cpu.Sample();
            Console.WriteLine(
                $"  [cpu] {m.Name} · {m.CurrentMhz:0} MHz / max {m.MaxMhz:0} MHz · uso {m.UsagePercent:0.0}% (primo {first.UsagePercent:0.0}%)");
            Check.That(!string.IsNullOrWhiteSpace(m.Name) && m.Name != "CPU", "CPU: nome non letto dal registro");
            Check.That(double.IsFinite(m.UsagePercent) && m.UsagePercent is >= 0 and <= 100,
                $"CPU: utilizzo fuori range ({m.UsagePercent})");
            Check.That(double.IsFinite(m.CurrentMhz) && m.CurrentMhz is >= 300 and <= 7000,
                $"CPU: clock corrente implausibile ({m.CurrentMhz:0} MHz)");
            Check.That(double.IsFinite(m.MaxMhz) && m.MaxMhz is >= 300 and <= 7000,
                $"CPU: clock massimo da registro implausibile ({m.MaxMhz:0} MHz)");
            Check.Equal(0, m.Cores.Count, "CPU: i core non devono essere letti senza DetailKind.CpuCores");
        }
        finally
        {
            cpu.Dispose();
        }

        var ram = new RamSampler();
        RamMetrics r = ram.Sample();
        Console.WriteLine($"  [ram] {r.UsedGb:0.0}/{r.TotalGb:0.0} GB ({r.UsagePercent:0.0}%) · {r.SpeedText}");
        Check.That(r.TotalGb > 1 && r.TotalGb < 4096, $"RAM: capacità totale implausibile ({r.TotalGb:0.0} GB)");
        Check.That(r.UsedGb >= 0 && r.UsedGb <= r.TotalGb + 0.01,
            $"RAM: usata ({r.UsedGb:0.0}) > totale ({r.TotalGb:0.0})");
        Check.That(double.IsFinite(r.UsagePercent) && r.UsagePercent is >= 0 and <= 100,
            $"RAM: percentuale fuori range ({r.UsagePercent})");
        Check.That(r.SpeedText == ram.SpeedText, "RAM: velocità non stabile fra le letture");
        Check.That(r.SpeedText.EndsWith("MT/s", StringComparison.Ordinal), "RAM: velocità SMBIOS assente");
        int ramMhz = LeadingInt(r.SpeedText);
        Check.That(ramMhz is >= 2000 and <= 10000, $"RAM: velocità SMBIOS implausibile ({ramMhz} MT/s)");
    }

    // ------------------------------------------------------------------ disco / rete reali

    private static void DiskAndNetworkTests()
    {
        using (var disk = new DiskSampler())
        {
            Thread.Sleep(250);
            DiskMetrics d = disk.Sample(includeVolumes: true);
            Console.WriteLine(
                $"  [disco] lettura {d.ReadBytesPerSecond / 1048576.0:0.00} MB/s · scrittura {d.WriteBytesPerSecond / 1048576.0:0.00} MB/s · volumi {d.Volumes.Count}");
            Check.That(d.Available, "disco: contatori PDH non disponibili");
            Check.That(double.IsFinite(d.ReadBytesPerSecond) && d.ReadBytesPerSecond >= 0,
                $"disco: lettura negativa ({d.ReadBytesPerSecond})");
            Check.That(double.IsFinite(d.WriteBytesPerSecond) && d.WriteBytesPerSecond >= 0,
                $"disco: scrittura negativa ({d.WriteBytesPerSecond})");
            Check.That(d.Volumes.Count > 0, "disco: nessun volume fisso riportato");
            foreach (VolumeInfo volume in d.Volumes)
            {
                Check.That(volume.Name.Length > 0 && volume.TotalGb > 0,
                    $"disco: volume non valido ({volume.Name}, {volume.TotalGb})");
                Check.That(volume.FreeGb >= 0 && volume.FreeGb <= volume.TotalGb + 0.01,
                    $"disco: spazio libero incoerente su {volume.Name}");
            }

            DiskMetrics without = disk.Sample(includeVolumes: false);
            Check.Equal(0, without.Volumes.Count, "disco: volumi letti senza DetailKind.Volumes");
            DiskMetrics cached = disk.Sample(includeVolumes: true);
            Check.That(ReferenceEquals(d.Volumes, cached.Volumes), "disco: volumi non serviti dalla cache di 5 s");
        }

        var net = new NetworkSampler();
        NetworkMetrics baseline = net.Sample(includeInterfaces: false);
        Thread.Sleep(260);
        NetworkMetrics n = net.Sample(includeInterfaces: true);
        Console.WriteLine(
            $"  [rete] {n.AdapterName} ({n.AdapterDescription}) · ↓{n.DownBytesPerSecond / 1048576.0:0.00} MB/s ↑{n.UpBytesPerSecond / 1048576.0:0.00} MB/s · link {n.LinkBitsPerSecond / 1e9:0.0} Gbps · {n.Interfaces.Count} interfacce");
        Check.Equal(1352, NetworkSampler.RowSize, "rete: dimensione MIB_IF_ROW2 inattesa");
        Check.Equal(0, baseline.Interfaces.Count, "rete: interfacce popolate senza DetailKind.Network");
        Check.That(double.IsFinite(n.DownBytesPerSecond) && n.DownBytesPerSecond >= 0,
            $"rete: download negativo ({n.DownBytesPerSecond})");
        Check.That(double.IsFinite(n.UpBytesPerSecond) && n.UpBytesPerSecond >= 0,
            $"rete: upload negativo ({n.UpBytesPerSecond})");
        Check.That(double.IsFinite(n.LinkBitsPerSecond) && n.LinkBitsPerSecond >= 0,
            $"rete: link negativo ({n.LinkBitsPerSecond})");
        Check.That(n.Interfaces.Count > 0, "rete: nessuna interfaccia attiva riportata");
        if (n.Interfaces.Count > 0)
        {
            Check.That(n.AdapterName.Length > 0 && n.AdapterName != "n/d",
                "rete: nome adattatore attivo mancante");
            Check.That(n.AdapterDescription.Length > 0, "rete: descrizione adattatore attivo mancante");
            Check.That(!n.AdapterName.Contains("Filter Driver", StringComparison.OrdinalIgnoreCase) &&
                       !n.AdapterDescription.Contains("Filter Driver", StringComparison.OrdinalIgnoreCase),
                "rete: scelto un filter driver invece della NIC fisica");
            foreach (NetworkInterfaceInfo nic in n.Interfaces)
                Check.That(nic.LinkBitsPerSecond >= 0 && nic.Alias.Length + nic.Description.Length > 0,
                    "rete: voce interfaccia non valida");
        }

        Check.Equal(0, net.Sample(includeInterfaces: false).Interfaces.Count,
            "rete: interfacce non azzerate quando il dettaglio non è richiesto");
        Check.That(n.LinkBitsPerSecond >= 0, "rete: link non valido");
    }

    // ------------------------------------------------------------------ GPU reale (salta se NVML assente)

    private static void GpuTests()
    {
        foreach (string path in GpuSampler.LibraryPaths)
            Check.That(Path.IsPathFullyQualified(path), $"GPU: percorso NVML non assoluto ({path})");

        using var gpu = new GpuSampler();
        bool ok = gpu.Open(0);
        if (!ok)
        {
            GpuMetrics absent = gpu.Sample();
            Console.WriteLine("  [gpu] NVML non disponibile: controlli GPU saltati");
            Check.That(!absent.Available && absent.DeviceCount == 0 && absent.Engines.Count == 0,
                "GPU: NVML assente deve degradare a GpuMetrics.Empty");
            return;
        }

        Thread.Sleep(200);
        GpuMetrics g = gpu.Sample();
        Console.WriteLine(
            $"  [gpu] {g.Name} · device {g.DeviceCount} · uso {g.UsagePercent:0}% · VRAM {g.VramUsedGb:0.0}/{g.VramTotalGb:0.0} GB · {g.TemperatureC:0} °C · {g.PowerW:0}/{g.PowerLimitW:0} W · {g.ClockMhz:0} MHz");
        Check.That(g.Available && gpu.Available, "GPU: sampler disponibile ma metrica non disponibile");
        Check.That(g.DeviceCount >= 1, $"GPU: DeviceCount inatteso ({g.DeviceCount})");
        Check.That(!string.IsNullOrWhiteSpace(g.Name), "GPU: nome NVML vuoto");
        Check.That(double.IsFinite(g.UsagePercent) && g.UsagePercent is >= 0 and <= 100,
            $"GPU: utilizzo fuori range ({g.UsagePercent})");
        Check.That(double.IsFinite(g.MemoryUtilizationPercent) && g.MemoryUtilizationPercent is >= 0 and <= 100,
            $"GPU: utilizzo memoria fuori range ({g.MemoryUtilizationPercent})");
        Check.That(g.VramTotalGb > 0.5 && g.VramUsedGb >= 0 && g.VramUsedGb <= g.VramTotalGb + 0.01,
            $"GPU: VRAM incoerente ({g.VramUsedGb:0.0}/{g.VramTotalGb:0.0})");
        Check.That(double.IsFinite(g.TemperatureC) && g.TemperatureC is >= 0 and <= 120,
            $"GPU: temperatura implausibile ({g.TemperatureC})");
        Check.That(double.IsFinite(g.PowerW) && g.PowerW is >= 0 and <= 1000,
            $"GPU: potenza implausibile ({g.PowerW})");
        Check.That(double.IsFinite(g.PowerLimitW) && g.PowerLimitW is >= 20 and <= 1000,
            $"GPU: limite di potenza implausibile ({g.PowerLimitW})");
        Check.That(double.IsFinite(g.ClockMhz) && g.ClockMhz is >= 100 and <= 5000,
            $"GPU: clock implausibile ({g.ClockMhz})");
        Check.Equal(0, g.Engines.Count, "GPU: engine popolati senza DetailKind.GpuEngines");

        using var engines = new GpuEngineSampler();
        IReadOnlyList<EngineLoad> e0 = engines.Sample();
        Thread.Sleep(260);
        IReadOnlyList<EngineLoad> e1 = engines.Sample();
        Console.WriteLine($"  [gpu-engine] {e1.Count} engine: " +
                          string.Join(" · ", e1.Take(8).Select(e => $"{e.Name} {e.Percent:0}%")));
        Check.That(e1.Count > 0, "GPU: nessun engine riportato da PDH");
        foreach (EngineLoad engine in e1)
        {
            Check.That(engine.Name.Length > 0 && double.IsFinite(engine.Percent) &&
                       engine.Percent is >= 0 and <= 100,
                $"GPU: engine non valido ({engine.Name} {engine.Percent})");
        }

        engines.Reset();
        engines.Reset(); // idempotente: la query PDH è già chiusa
    }

    // ------------------------------------------------------------------ SensorService

    private static void SensorServiceTests()
    {
        const DetailKind allDetails = DetailKind.CpuCores | DetailKind.GpuEngines | DetailKind.Volumes |
                                      DetailKind.Network;
        var service = new SensorService();
        var gate = new object();
        var snapshots = new List<SensorSnapshot>();
        var threadIds = new HashSet<int>();
        int mainThread = Environment.CurrentManagedThreadId;
        int detailsOff = 0;
        double detailFreeTickMs = -1;

        service.SnapshotUpdated += snapshot =>
        {
            int threadId = Environment.CurrentManagedThreadId;
            double tickMs = service.LastTickMs;
            lock (gate)
            {
                snapshots.Add(snapshot);
                threadIds.Add(threadId);
                if (Volatile.Read(ref detailsOff) == 1 && IsDetailFree(snapshot))
                    detailFreeTickMs = tickMs;
            }
        };

        service.SetDetails(allDetails);
        service.SetInterval("a", 0.5);
        service.Start();
        service.Start(); // idempotente
        Check.That(service.IsRunning, "servizio: non attivo dopo Start");
        Check.Equal(1, service.ActiveWidgetCount, "servizio: widget attivi dopo SetInterval");
        Check.Equal(allDetails, service.Details, "servizio: maschera dettagli non registrata");

        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < 2300)
        {
            lock (gate)
            {
                if (snapshots.Count >= 5) break;
            }

            Thread.Sleep(15);
        }

        SensorSnapshot[] firstRun;
        int[] threadSet;
        lock (gate)
        {
            firstRun = snapshots.ToArray();
            threadSet = threadIds.ToArray();
        }

        double averageWithDetails = service.AverageTickMs;
        long ticksWithDetails = service.TickCount;
        Console.WriteLine(
            $"  [servizio] {firstRun.Length} snapshot in {elapsed.ElapsedMilliseconds} ms · {ticksWithDetails} tick · media {averageWithDetails:0.00} ms/tick con dettagli");
        Check.That(firstRun.Length >= 2, $"servizio: attesi almeno 2 snapshot, trovati {firstRun.Length}");
        Check.That(firstRun.Length >= 3, $"servizio: cadenza 0,5 s non rispettata ({firstRun.Length} snapshot)");
        for (int i = 1; i < firstRun.Length; i++)
            Check.That(firstRun[i].CapturedUtc > firstRun[i - 1].CapturedUtc,
                $"servizio: CapturedUtc non cresce allo snapshot {i}");

        Check.That(threadSet.Length == 1, $"servizio: eventi da {threadSet.Length} thread diversi");
        Check.That(!threadSet.Contains(mainThread), "servizio: evento sollevato sul thread chiamante/UI");

        SensorSnapshot last = firstRun[^1];
        Check.That(last.Cpu.UsagePercent is >= 0 and <= 100, "servizio: CPU usage fuori range");
        Check.That(last.Cpu.Cores.Count > 0, "servizio: core CPU mancanti con dettaglio attivo");
        Check.That(last.Cpu.Name.Length > 0 && last.Cpu.CurrentMhz is >= 300 and <= 7000,
            "servizio: CPU nome/clock non validi");
        Check.That(last.Ram.TotalGb > 1 && last.Ram.UsedGb >= 0 && last.Ram.UsedGb <= last.Ram.TotalGb + 0.01,
            "servizio: RAM incoerente");
        Check.That(last.Network.DownBytesPerSecond >= 0 && last.Network.UpBytesPerSecond >= 0,
            "servizio: rete negativa");
        Check.That(last.Network.Interfaces.Count > 0, "servizio: interfacce mancanti con dettaglio attivo");
        Check.That(last.Disk.Available && last.Disk.ReadBytesPerSecond >= 0 && last.Disk.WriteBytesPerSecond >= 0,
            "servizio: disco non valido");
        Check.That(last.Disk.Volumes.Count > 0, "servizio: volumi mancanti con dettaglio attivo");
        Console.WriteLine(
            $"  [servizio] core {last.Cpu.Cores.Count} · volumi {last.Disk.Volumes.Count} · engine GPU {last.Gpu.Engines.Count} · interfacce {last.Network.Interfaces.Count}");
        if (last.Gpu.Available)
        {
            Check.That(last.Gpu.DeviceCount >= 1, "servizio: DeviceCount GPU mancante");
            Check.That(last.Gpu.Engines.Count > 0, "servizio: engine GPU mancanti con dettaglio attivo");
        }
        else
        {
            Console.WriteLine("  [servizio] GPU non disponibile: controlli GPU del servizio saltati");
        }

        Check.That(double.IsFinite(averageWithDetails) && averageWithDetails > 0 && averageWithDetails < 100,
            $"servizio: tempo medio tick con dettagli implausibile ({averageWithDetails:0.00} ms)");

        // dettagli spenti: il tick successivo deve azzerare le liste
        long lastDetailsTicks = service.TickCount;
        Volatile.Write(ref detailsOff, 1);
        service.SetDetails(DetailKind.None);
        bool cleared = WaitUntil(() =>
        {
            lock (gate)
            {
                return snapshots.Count > 0 && service.TickCount > lastDetailsTicks &&
                       IsDetailFree(snapshots[^1]);
            }
        }, 1500);
        Check.That(cleared, "servizio: dettagli non azzerati dopo SetDetails(None)");
        SensorSnapshot noDetails;
        lock (gate) noDetails = snapshots[^1];
        Check.Equal(0, noDetails.Cpu.Cores.Count, "servizio: core ancora presenti senza richiesta");
        Check.Equal(0, noDetails.Gpu.Engines.Count, "servizio: engine ancora presenti senza richiesta");
        Check.Equal(0, noDetails.Disk.Volumes.Count, "servizio: volumi ancora presenti senza richiesta");
        Check.Equal(0, noDetails.Network.Interfaces.Count, "servizio: interfacce ancora presenti senza richiesta");
        Console.WriteLine($"  [servizio] tick senza dettagli: {detailFreeTickMs:0.00} ms");
        Check.That(detailFreeTickMs >= 0 && detailFreeTickMs < 60,
            $"servizio: tick senza dettagli troppo lento ({detailFreeTickMs:0.00} ms)");

        // nessun widget attivo: il thread dorme e non pubblica altri tick
        service.RemoveWidget("a");
        Check.Equal(0, service.ActiveWidgetCount, "servizio: widget ancora attivo dopo RemoveWidget");
        Thread.Sleep(150);
        int afterRemove;
        lock (gate) afterRemove = snapshots.Count;
        Thread.Sleep(750);
        int idle;
        lock (gate) idle = snapshots.Count;
        Check.That(idle == afterRemove, $"servizio: continua a campionare senza widget ({afterRemove} → {idle})");

        // UpdateAi senza widget: unione immediata e notifica sul thread sampler
        SensorSnapshot beforeAi;
        lock (gate) beforeAi = snapshots[^1];
        var ai = new AiSnapshot
        {
            FetchedUtc = DateTime.UtcNow,
            Status = "sensor-test",
            DeepSeekBalance = "42,00 USD",
        };
        service.UpdateAi(ai);
        bool aiArrived = WaitUntil(() =>
        {
            lock (gate) return snapshots.Count > 0 && ReferenceEquals(snapshots[^1].Ai, ai);
        }, 1000);
        Check.That(aiArrived, "servizio: UpdateAi non ha pubblicato subito lo snapshot");
        if (aiArrived)
        {
            SensorSnapshot aiSnapshot;
            lock (gate) aiSnapshot = snapshots[^1];
            Check.That(ReferenceEquals(service.Current, aiSnapshot), "servizio: Current non aggiornato dopo UpdateAi");
            Check.Equal("42,00 USD", aiSnapshot.Ai.DeepSeekBalance, "servizio: AI non unita allo snapshot");
            Check.That(aiSnapshot.CapturedUtc > beforeAi.CapturedUtc, "servizio: CapturedUtc non cresce dopo UpdateAi");
            Check.That(aiSnapshot.Cpu.Name == beforeAi.Cpu.Name && aiSnapshot.Cpu.Cores.Count == 0,
                "servizio: UpdateAi ha perso i dati sensori correnti");
            int[] afterThreads;
            lock (gate) afterThreads = threadIds.ToArray();
            Check.That(afterThreads.Length == 1 && afterThreads[0] != mainThread,
                "servizio: UpdateAi ha notificato da un thread diverso dal sampler");
            Console.WriteLine($"  [servizio] UpdateAi notificato sul thread sampler in {elapsed.ElapsedMilliseconds} ms");
        }

        // Stop: thread terminato e nessun nuovo snapshot
        service.Stop();
        Check.That(!service.IsRunning, "servizio: thread ancora attivo dopo Stop");
        int stopped;
        lock (gate) stopped = snapshots.Count;
        Thread.Sleep(300);
        lock (gate) Check.Equal(stopped, snapshots.Count, "servizio: snapshot pubblicati dopo Stop");

        // riavvio: Start idempotente, il campionamento riparte e conserva l'AI
        service.SetInterval("b", 0.5);
        service.Start();
        service.Start();
        Check.That(service.IsRunning, "servizio: non riparte dopo Stop/Start");
        bool restarted = WaitUntil(() =>
        {
            lock (gate) return snapshots.Count > stopped && snapshots[^1].Cpu.Name.Length > 0;
        }, 1500);
        Check.That(restarted, "servizio: nessuno snapshot dopo il riavvio");
        if (restarted)
        {
            SensorSnapshot resumed;
            lock (gate) resumed = snapshots[^1];
            Check.That(ReferenceEquals(resumed.Ai, ai), "servizio: l'AI non è conservata dopo Stop/Start");
        }

        service.Dispose();
        service.Dispose(); // idempotente
        Check.That(!service.IsRunning, "servizio: thread ancora attivo dopo Dispose");
        int disposedCount;
        lock (gate) disposedCount = snapshots.Count;
        Thread.Sleep(300);
        lock (gate) Check.Equal(disposedCount, snapshots.Count, "servizio: snapshot pubblicati dopo Dispose");
        bool startThrew = false;
        try { service.Start(); }
        catch (ObjectDisposedException) { startThrew = true; }
        Check.That(startThrew, "servizio: Start dopo Dispose deve lanciare ObjectDisposedException");
    }

    private static bool IsDetailFree(SensorSnapshot snapshot) =>
        snapshot.Cpu.Cores.Count == 0 && snapshot.Gpu.Engines.Count == 0 &&
        snapshot.Disk.Volumes.Count == 0 && snapshot.Network.Interfaces.Count == 0;

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(10);
        }

        return condition();
    }
}
