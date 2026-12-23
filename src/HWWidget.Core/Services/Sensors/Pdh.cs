using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Wrapper minimale di PDH: query con contatori inglesi (indipendenti dalla lingua
/// del sistema), lettura di un singolo valore o di un array wildcard, chiusura certa.
/// Nessuna allocazione non gestita sopravvive a <see cref="PdhQuery.Dispose"/>.
/// </summary>
internal static class PdhNative
{
    public const uint FmtDouble = 0x00000200;
    public const uint MoreData = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    public struct FmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FmtCounterValueItem
    {
        public IntPtr Name;
        public FmtCounterValue Value;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, SetLastError = false)]
    public static extern uint PdhAddEnglishCounter(IntPtr query, string fullCounterPath, IntPtr userData,
        out IntPtr counter);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type,
        out FmtCounterValue value);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", CharSet = CharSet.Unicode,
        SetLastError = false)]
    public static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize,
        ref uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll", SetLastError = false)]
    public static extern uint PdhCloseQuery(IntPtr query);
}

internal readonly struct PdhCounterRow
{
    public PdhCounterRow(string name, double value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }
    public double Value { get; }
}

/// <summary>Query PDH con uno o più contatori; apre, fa il primo collect e chiude in modo idempotente.</summary>
internal sealed class PdhQuery : IDisposable
{
    private readonly IntPtr[] _counters;
    private IntPtr _query;

    private PdhQuery(IntPtr query, int counterCount)
    {
        _query = query;
        _counters = new IntPtr[counterCount];
    }

    public bool IsOpen => _query != IntPtr.Zero;
    public int CounterCount => _counters.Length;
    public IntPtr Counter(int index) => _counters[index];

    /// <summary>Apre la query e aggiunge tutti i contatori; null se un contatore non esiste.</summary>
    public static PdhQuery? TryOpen(params string[] counterPaths)
    {
        if (counterPaths.Length == 0) return null;
        uint status = PdhNative.PdhOpenQuery(null, IntPtr.Zero, out IntPtr query);
        if (status != 0 || query == IntPtr.Zero) return null;

        var result = new PdhQuery(query, counterPaths.Length);
        try
        {
            for (int i = 0; i < counterPaths.Length; i++)
            {
                if (PdhNative.PdhAddEnglishCounter(query, counterPaths[i], IntPtr.Zero, out IntPtr counter) != 0 ||
                    counter == IntPtr.Zero)
                {
                    result.Dispose();
                    return null;
                }

                result._counters[i] = counter;
            }

            if (PdhNative.PdhCollectQueryData(query) != 0)
            {
                result.Dispose();
                return null;
            }

            return result;
        }
        catch
        {
            result.Dispose();
            return null;
        }
    }

    public bool Collect() => _query != IntPtr.Zero && PdhNative.PdhCollectQueryData(_query) == 0;

    /// <summary>Valore formattato come double; false se il contatore non è pronto o il valore non è finito.</summary>
    public static bool TryReadValue(IntPtr counter, out double value)
    {
        value = 0;
        if (counter == IntPtr.Zero) return false;
        uint status = PdhNative.PdhGetFormattedCounterValue(counter, PdhNative.FmtDouble, out _, out var raw);
        if (status != 0 || raw.CStatus != 0 || !double.IsFinite(raw.DoubleValue)) return false;
        value = raw.DoubleValue;
        return true;
    }

    /// <summary>Legge un contatore wildcard: una riga per istanza, buffer nativo liberato nel finally.</summary>
    public static List<PdhCounterRow> ReadArray(IntPtr counter)
    {
        var rows = new List<PdhCounterRow>();
        if (counter == IntPtr.Zero) return rows;

        uint size = 0;
        uint count = 0;
        uint status = PdhNative.PdhGetFormattedCounterArray(counter, PdhNative.FmtDouble, ref size, ref count,
            IntPtr.Zero);
        if (status != PdhNative.MoreData || size == 0 || count == 0) return rows;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            status = PdhNative.PdhGetFormattedCounterArray(counter, PdhNative.FmtDouble, ref size, ref count, buffer);
            if (status != 0) return rows;

            int itemSize = Marshal.SizeOf<PdhNative.FmtCounterValueItem>();
            if (count > (uint)(size / (uint)itemSize) + 1) return rows;
            rows.Capacity = (int)count;
            for (uint i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<PdhNative.FmtCounterValueItem>(
                    buffer + checked((int)(i * (uint)itemSize)));
                if (item.Value.CStatus != 0 || !double.IsFinite(item.Value.DoubleValue)) continue;
                string name = Marshal.PtrToStringUni(item.Name) ?? "";
                rows.Add(new PdhCounterRow(name, item.Value.DoubleValue));
            }
        }
        catch
        {
            rows.Clear();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return rows;
    }

    public void Dispose()
    {
        IntPtr query = _query;
        _query = IntPtr.Zero;
        if (query != IntPtr.Zero)
        {
            try { _ = PdhNative.PdhCloseQuery(query); } catch { }
        }
    }
}
