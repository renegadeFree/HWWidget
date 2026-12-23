using System;
using System.Collections.Generic;

namespace HWWidgetNext.Ui;

/// <summary>Campione immutabile di una serie: timestamp UTC e valore primario/secondario.</summary>
public readonly record struct SeriesSample(DateTime TimestampUtc, double A, double B)
{
    public bool HasSecondary => !double.IsNaN(B);
}

/// <summary>
/// Ring buffer con timestamp. Vive nello <see cref="WidgetSeriesStore"/> e non nel
/// visual tree: ricreare la vista non perde lo storico. I timestamp strettamente
/// crescenti evitano doppioni quando la shell riapplica lo stesso snapshot.
/// </summary>
public sealed class SeriesBuffer
{
    public const int DefaultCapacity = 1200;

    private readonly double[] _a;
    private readonly double[] _b;
    private readonly long[] _ticks;
    private int _head;
    private int _count;
    private int _hasSecondary;

    public string Key { get; }
    public int Capacity { get; }
    public int Count => _count;
    public bool HasSecondary => _hasSecondary != 0;

    public DateTime? LatestTimestampUtc =>
        _count == 0 ? null : new DateTime(_ticks[Physical(_count - 1)], DateTimeKind.Utc);

    public DateTime? OldestTimestampUtc =>
        _count == 0 ? null : new DateTime(_ticks[Physical(0)], DateTimeKind.Utc);

    public SeriesBuffer(string key, int capacity = DefaultCapacity)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Chiave serie mancante.", nameof(key));
        if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacità minima 2.");
        Key = key;
        Capacity = capacity;
        _a = new double[capacity];
        _b = new double[capacity];
        _ticks = new long[capacity];
    }

    /// <summary>Indice logico: 0 = campione più vecchio, Count-1 = più recente.</summary>
    public SeriesSample this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            int p = Physical(index);
            return new SeriesSample(new DateTime(_ticks[p], DateTimeKind.Utc), _a[p], _b[p]);
        }
    }

    public void Push(DateTime timestampUtc, double a, double b = double.NaN)
    {
        long ticks = timestampUtc.Kind == DateTimeKind.Utc
            ? timestampUtc.Ticks
            : timestampUtc.ToUniversalTime().Ticks;
        if (_count > 0 && ticks <= _ticks[Physical(_count - 1)]) return;
        if (!double.IsFinite(a)) a = 0;
        bool hasB = double.IsFinite(b);
        if (!hasB) b = double.NaN;

        _a[_head] = a;
        _b[_head] = b;
        _ticks[_head] = ticks;
        if (hasB) _hasSecondary = 1;
        _head = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;
    }

    /// <summary>Comodità per test: timestamp automatico a +1 s dal ultimo campione.</summary>
    public void Push(double a, double b = double.NaN)
    {
        DateTime ts = _count == 0
            ? new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            : LatestTimestampUtc!.Value.AddSeconds(1);
        Push(ts, a, b);
    }

    public void Clear()
    {
        Array.Clear(_a);
        Array.Clear(_b);
        Array.Clear(_ticks);
        _head = 0;
        _count = 0;
        _hasSecondary = 0;
    }

    /// <summary>Primo indice logico che cade nella finestra (inclusiva) che termina all'ultimo campione.</summary>
    public int WindowStartIndex(double windowSeconds)
    {
        if (_count == 0) return 0;
        if (!double.IsFinite(windowSeconds) || windowSeconds <= 0) return 0;
        long last = _ticks[Physical(_count - 1)];
        // Oltre ~10 anni non ha senso e si evita l'overflow dei tick.
        double seconds = Math.Min(windowSeconds, 315_576_000d);
        long delta = (long)Math.Ceiling(seconds * TimeSpan.TicksPerSecond);
        long cutoff = last <= delta ? 0 : last - delta;
        for (int i = 0; i < _count; i++)
            if (_ticks[Physical(i)] >= cutoff) return i;
        return _count;
    }

    public int CountInWindow(double windowSeconds) => _count - WindowStartIndex(windowSeconds);

    public double WindowMax(double windowSeconds, out bool hasSecondary)
    {
        int start = WindowStartIndex(windowSeconds);
        double max = 0;
        bool anyB = false;
        for (int i = start; i < _count; i++)
        {
            int p = Physical(i);
            double a = _a[p];
            if (double.IsFinite(a) && a > max) max = a;
            double b = _b[p];
            if (!double.IsNaN(b))
            {
                anyB = true;
                if (double.IsFinite(b) && b > max) max = b;
            }
        }
        hasSecondary = anyB;
        return max;
    }

    private int Physical(int logicalIndex)
    {
        int p = _head - _count + logicalIndex;
        if (p < 0) p += Capacity;
        return p;
    }
}

/// <summary>
/// Contenitore delle serie di un widget, condiviso fra rebuild della vista. La shell
/// crea lo store una volta per widget e lo passa a ogni nuova <c>WidgetView</c>.
/// </summary>
public sealed class WidgetSeriesStore
{
    private readonly Dictionary<string, SeriesBuffer> _buffers = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public int Capacity { get; }
    public int Count { get { lock (_gate) return _buffers.Count; } }

    public WidgetSeriesStore(int capacity = SeriesBuffer.DefaultCapacity)
    {
        if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity), "Capacità minima 2.");
        Capacity = capacity;
    }

    public SeriesBuffer Get(string key)
    {
        lock (_gate)
        {
            if (!_buffers.TryGetValue(key, out SeriesBuffer? buffer))
            {
                buffer = new SeriesBuffer(key, Capacity);
                _buffers.Add(key, buffer);
            }
            return buffer;
        }
    }

    public SeriesBuffer? Find(string key)
    {
        lock (_gate) return _buffers.TryGetValue(key, out SeriesBuffer? buffer) ? buffer : null;
    }

    public void Clear()
    {
        lock (_gate)
        {
            foreach (SeriesBuffer buffer in _buffers.Values) buffer.Clear();
        }
    }
}
