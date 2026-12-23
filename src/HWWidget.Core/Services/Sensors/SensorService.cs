using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Unico punto di campionamento dell'app: un thread dedicato (mai il thread UI) legge i
/// sensori e pubblica <see cref="SensorSnapshot"/> immutabili. Gli eventi vengono sempre
/// sollevati su quel thread; la UI deve solo fare dispatch/binding.
///
/// - Senza widget attivi il thread dorme su un evento (nessun busy-wait, nessun tick).
/// - I dettagli pesanti (core CPU, engine GPU, volumi, interfacce) si campionano solo se
///   richiesti con <see cref="SetDetails"/> e vengono azzerati quando non più richiesti.
/// - <see cref="UpdateAi"/> unisce uno snapshot AI thread-safe e lo pubblica subito.
/// </summary>
public sealed class SensorService : IDisposable
{
    public const double MinIntervalSeconds = 0.25;
    public const double MaxIntervalSeconds = 10.0;
    private const int JoinTimeoutMs = 5000;

    private readonly object _lifecycle = new();
    private readonly object _widgetLock = new();
    private readonly object _aiLock = new();
    private readonly Dictionary<string, double> _intervals = new(StringComparer.Ordinal);
    private readonly AutoResetEvent _wake = new(false);

    private SensorSnapshot _current;
    private AiSnapshot _ai = AiSnapshot.Empty;
    private long _aiRevision;
    private int _aiPending;
    private int _detailMask;
    private int _forceTick;
    private int _disposed;

    private Thread? _thread;
    private volatile bool _stopRequested;

    private long _lastTickTicks;
    private long _tickCount;
    private long _totalTickTicks;
    private long _lastTickDurationTicks;
    private long _publishedCount;
    private DateTime _lastCapturedUtc = DateTime.MinValue;

    public SensorService()
    {
        _current = SensorSnapshot.Empty(DateTime.UtcNow);
    }

    /// <summary>Sollevato sul thread sampler dopo ogni tick o aggiornamento AI.</summary>
    public event Action<SensorSnapshot>? SnapshotUpdated;

    /// <summary>Ultimo snapshot pubblicato; lettura atomica, l'oggetto non viene più modificato.</summary>
    public SensorSnapshot Current => Volatile.Read(ref _current);

    public bool IsRunning => Volatile.Read(ref _thread) is { IsAlive: true };

    /// <summary>Numero di tick sensori completati (esclusi gli aggiornamenti AI-only).</summary>
    public long TickCount => Interlocked.Read(ref _tickCount);

    /// <summary>Numero totale di snapshot pubblicati (tick sensori + aggiornamenti AI).</summary>
    public long PublishedCount => Interlocked.Read(ref _publishedCount);

    /// <summary>Durata dell'ultimo tick sensori, in millisecondi (solo campionamento, esclusi gli handler).</summary>
    public double LastTickMs =>
        Interlocked.Read(ref _lastTickDurationTicks) * 1000.0 / Stopwatch.Frequency;

    /// <summary>Durata media dei tick sensori dall'avvio, in millisecondi.</summary>
    public double AverageTickMs
    {
        get
        {
            long count = Interlocked.Read(ref _tickCount);
            if (count <= 0) return 0;
            return Interlocked.Read(ref _totalTickTicks) * 1000.0 / Stopwatch.Frequency / count;
        }
    }

    public int ActiveWidgetCount
    {
        get
        {
            lock (_widgetLock) return _intervals.Count;
        }
    }

    public DetailKind Details => (DetailKind)Volatile.Read(ref _detailMask);

    /// <summary>Avvia il thread sampler. Idempotente: se già attivo non fa nulla.</summary>
    public void Start()
    {
        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_thread is { IsAlive: true }) return;

            _stopRequested = false;
            Interlocked.Exchange(ref _forceTick, 0);
            _lastTickTicks = 0;
            try { _wake.Reset(); } catch (ObjectDisposedException) { return; }

            var thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "HWWidget.Sensors",
            };
            Volatile.Write(ref _thread, thread);
            thread.Start();
        }
    }

    /// <summary>Ferma il thread e attende l'uscita (e quindi la chiusura di PDH/NVML).</summary>
    public void Stop()
    {
        Thread? thread;
        lock (_lifecycle)
        {
            _stopRequested = true;
            SignalWake();
            thread = _thread;
        }

        if (thread != null && !ReferenceEquals(thread, Thread.CurrentThread) && thread.IsAlive)
        {
            try { thread.Join(JoinTimeoutMs); } catch (ThreadStateException) { } catch (ThreadInterruptedException) { }
        }

        lock (_lifecycle)
        {
            if (thread != null && !thread.IsAlive && ReferenceEquals(_thread, thread)) _thread = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _stopRequested = true;
        SignalWake();
        Thread? thread = Volatile.Read(ref _thread);
        if (thread != null && !ReferenceEquals(thread, Thread.CurrentThread) && thread.IsAlive)
        {
            try { thread.Join(JoinTimeoutMs); } catch (ThreadStateException) { } catch (ThreadInterruptedException) { }
        }

        lock (_lifecycle)
        {
            if (thread != null && !thread.IsAlive) _thread = null;
        }

        try { _wake.Dispose(); } catch { }
    }

    /// <summary>Registra/aggiorna l'intervallo di un widget attivo; il tick usa il minimo fra i widget.</summary>
    public void SetInterval(string widgetId, double seconds)
    {
        if (string.IsNullOrWhiteSpace(widgetId) || Volatile.Read(ref _disposed) != 0) return;
        if (!double.IsFinite(seconds)) seconds = 1.0;
        seconds = Math.Clamp(seconds, MinIntervalSeconds, MaxIntervalSeconds);
        lock (_widgetLock) _intervals[widgetId] = seconds;
        SignalWake();
    }

    /// <summary>Rimuove un widget; se non ne restano il thread smette di campionare e dorme.</summary>
    public void RemoveWidget(string widgetId)
    {
        if (string.IsNullOrEmpty(widgetId) || Volatile.Read(ref _disposed) != 0) return;
        bool removed;
        lock (_widgetLock) removed = _intervals.Remove(widgetId);
        if (removed) SignalWake();
    }

    /// <summary>
    /// Maschera dei dettagli richiesti (unione dei popup aperti). Un cambio forza un tick
    /// immediato, così le liste compaiono/spariscono senza attendere l'intervallo.
    /// </summary>
    public void SetDetails(DetailKind demand)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        int mask = (int)demand;
        int old = Interlocked.Exchange(ref _detailMask, mask);
        if (old != mask) Interlocked.Exchange(ref _forceTick, 1);
        SignalWake();
    }

    /// <summary>
    /// Sostituisce l'ultimo snapshot AI e lo unisce subito allo snapshot sensori corrente,
    /// pubblicando un nuovo <see cref="SensorSnapshot"/> sul thread sampler. L'oggetto
    /// <paramref name="ai"/> passa di proprietà al servizio: non va modificato dopo la chiamata.
    /// </summary>
    public void UpdateAi(AiSnapshot ai)
    {
        if (ai is null || Volatile.Read(ref _disposed) != 0) return;
        lock (_aiLock)
        {
            _ai = ai;
            _aiRevision++;
            Interlocked.Exchange(ref _aiPending, 1);
        }

        SignalWake();
    }

    // ------------------------------------------------------------------ thread sampler

    private void Run()
    {
        SensorResources? resources = null;
        try
        {
            resources = new SensorResources();
            RunTick(resources);

            while (!_stopRequested)
            {
                if (Volatile.Read(ref _aiPending) != 0)
                {
                    PublishAiUpdate();
                    continue;
                }

                bool hasWidgets = HasWidgets(out double intervalSeconds);

                // Un cambio di dettagli (es. popup chiuso) forza un tick anche se non ci sono
                // widget attivi: così le liste non richieste vengono azzerate subito.
                if (Interlocked.Exchange(ref _forceTick, 0) != 0)
                {
                    RunTick(resources);
                    continue;
                }

                if (!hasWidgets)
                {
                    _wake.WaitOne();
                    continue;
                }

                long due = _lastTickTicks + SecondsToStopwatchTicks(intervalSeconds);
                long remaining = due - Stopwatch.GetTimestamp();
                if (remaining > 0)
                {
                    double waitMs = remaining * 1000.0 / Stopwatch.Frequency;
                    int timeout = waitMs >= int.MaxValue ? int.MaxValue : Math.Max(1, (int)Math.Ceiling(waitMs));
                    _wake.WaitOne(timeout);
                    continue;
                }

                RunTick(resources);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch
        {
            // un errore imprevisto non deve abbattere il processo: si degrada tenendo l'ultimo snapshot
        }
        finally
        {
            if (resources != null)
            {
                try { resources.Dispose(); } catch { }
            }
        }
    }

    private void RunTick(SensorResources resources)
    {
        long started = Stopwatch.GetTimestamp();
        int mask = Volatile.Read(ref _detailMask);
        (AiSnapshot ai, long aiRevision) = ReadAi();

        CpuMetrics cpu;
        try { cpu = resources.Cpu.Sample(); }
        catch { cpu = CpuMetrics.Empty; }

        GpuMetrics gpu;
        try { gpu = resources.Gpu.Sample(); }
        catch { gpu = GpuMetrics.Empty; }

        IReadOnlyList<EngineLoad> engines = Array.Empty<EngineLoad>();
        if (gpu.Available && (mask & (int)DetailKind.GpuEngines) != 0)
        {
            try { engines = resources.Engines.Sample(); }
            catch { engines = Array.Empty<EngineLoad>(); }
        }
        else
        {
            resources.Engines.Reset();
        }

        if (engines.Count > 0) gpu = gpu with { Engines = engines };

        IReadOnlyList<CoreLoad> cores = Array.Empty<CoreLoad>();
        if ((mask & (int)DetailKind.CpuCores) != 0)
        {
            try { cores = resources.Cores.Sample(); }
            catch { cores = Array.Empty<CoreLoad>(); }
        }
        else
        {
            resources.Cores.Reset();
        }

        cpu = cpu with { Cores = cores };

        RamMetrics ram;
        try { ram = resources.Ram.Sample(); }
        catch { ram = RamMetrics.Empty; }

        DiskMetrics disk;
        try { disk = resources.Disk.Sample((mask & (int)DetailKind.Volumes) != 0); }
        catch { disk = DiskMetrics.Empty; }

        NetworkMetrics network;
        try { network = resources.Network.Sample((mask & (int)DetailKind.Network) != 0); }
        catch { network = NetworkMetrics.Empty; }

        var snapshot = new SensorSnapshot(NextCapturedUtc(), cpu, gpu, ram, disk, network, ai);
        long elapsed = Stopwatch.GetTimestamp() - started;

        Interlocked.Increment(ref _tickCount);
        Interlocked.Add(ref _totalTickTicks, elapsed);
        Interlocked.Exchange(ref _lastTickDurationTicks, elapsed);
        _lastTickTicks = Stopwatch.GetTimestamp();

        Publish(snapshot);
        ClearAiPendingIfUnchanged(aiRevision);
    }

    private void PublishAiUpdate()
    {
        (AiSnapshot ai, long revision) = ReadAi();
        SensorSnapshot previous = Volatile.Read(ref _current);
        var snapshot = previous with { CapturedUtc = NextCapturedUtc(), Ai = ai };
        Publish(snapshot);
        ClearAiPendingIfUnchanged(revision);
    }

    private void Publish(SensorSnapshot snapshot)
    {
        Volatile.Write(ref _current, snapshot);
        Interlocked.Increment(ref _publishedCount);

        Action<SensorSnapshot>? handlers = SnapshotUpdated;
        if (handlers == null) return;
        foreach (Action<SensorSnapshot> handler in handlers.GetInvocationList())
        {
            try { handler(snapshot); }
            catch { /* un subscriber rotto non deve fermare il campionamento */ }
        }
    }

    private DateTime NextCapturedUtc()
    {
        DateTime now = DateTime.UtcNow;
        if (now <= _lastCapturedUtc) now = _lastCapturedUtc.AddTicks(1);
        _lastCapturedUtc = now;
        return now;
    }

    private (AiSnapshot Ai, long Revision) ReadAi()
    {
        lock (_aiLock) return (_ai, _aiRevision);
    }

    private void ClearAiPendingIfUnchanged(long revision)
    {
        lock (_aiLock)
        {
            if (_aiRevision == revision) Interlocked.Exchange(ref _aiPending, 0);
        }
    }

    private bool HasWidgets(out double minIntervalSeconds)
    {
        lock (_widgetLock)
        {
            if (_intervals.Count == 0)
            {
                minIntervalSeconds = 1.0;
                return false;
            }

            double min = double.MaxValue;
            foreach (double value in _intervals.Values)
                if (value < min) min = value;
            minIntervalSeconds = min;
            return true;
        }
    }

    private static long SecondsToStopwatchTicks(double seconds)
        => Math.Max(1L, (long)Math.Ceiling(seconds * Stopwatch.Frequency));

    private void SignalWake()
    {
        try { _wake.Set(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Risorse native possedute dal thread sampler; create all'avvio del thread, chiuse all'uscita.</summary>
    private sealed class SensorResources : IDisposable
    {
        public SensorResources()
        {
            Cpu = new CpuSampler();
            Ram = new RamSampler();
            Disk = new DiskSampler();
            Network = new NetworkSampler();
            Gpu = new GpuSampler();
            Cores = new CpuCoreSampler();
            Engines = new GpuEngineSampler();
            try { Gpu.Open(0); } catch { }
        }

        public CpuSampler Cpu { get; }
        public RamSampler Ram { get; }
        public DiskSampler Disk { get; }
        public NetworkSampler Network { get; }
        public GpuSampler Gpu { get; }
        public CpuCoreSampler Cores { get; }
        public GpuEngineSampler Engines { get; }

        public void Dispose()
        {
            try { Cores.Dispose(); } catch { }
            try { Engines.Dispose(); } catch { }
            try { Gpu.Dispose(); } catch { }
            try { Disk.Dispose(); } catch { }
        }
    }
}
