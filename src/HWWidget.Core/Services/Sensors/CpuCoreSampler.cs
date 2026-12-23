using System;
using System.Collections.Generic;
using System.Globalization;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Carico per core via PDH (<c>\Processor Information(*)\% Processor Time</c>, fallback
/// <c>\Processor(*)</c>). La query viene aperta solo quando <see cref="DetailKind.CpuCores"/>
/// è richiesto e chiusa da <see cref="Reset"/> quando non serve più.
/// </summary>
public sealed class CpuCoreSampler : IDisposable
{
    private const string PrimaryCounter = @"\Processor Information(*)\% Processor Time";
    private const string FallbackCounter = @"\Processor(*)\% Processor Time";

    private PdhQuery? _query;
    private bool _triedOpen;

    /// <summary>Una riga per core, ordinata per gruppo/indice; lista nuova a ogni chiamata.</summary>
    public IReadOnlyList<CoreLoad> Sample()
    {
        EnsureOpen();
        PdhQuery? query = _query;
        if (query == null) return Array.Empty<CoreLoad>();

        try
        {
            if (!query.Collect()) return Array.Empty<CoreLoad>();
            List<PdhCounterRow> rows = PdhQuery.ReadArray(query.Counter(0));
            if (rows.Count == 0) return Array.Empty<CoreLoad>();

            var parsed = new List<(int Group, int Index, double Percent)>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                string instance = rows[i].Name;
                if (instance.StartsWith("_Total", StringComparison.OrdinalIgnoreCase)) continue;
                int index = CoreIndex(instance);
                if (index < 0) continue;
                parsed.Add((GroupIndex(instance), index, Math.Clamp(rows[i].Value, 0, 100)));
            }

            if (parsed.Count == 0) return Array.Empty<CoreLoad>();
            parsed.Sort(static (a, b) => a.Group != b.Group
                ? a.Group.CompareTo(b.Group)
                : a.Index.CompareTo(b.Index));

            int maxGroup = 0;
            for (int i = 0; i < parsed.Count; i++)
                if (parsed[i].Group > maxGroup) maxGroup = parsed[i].Group;

            var result = new CoreLoad[parsed.Count];
            for (int i = 0; i < parsed.Count; i++)
            {
                var core = parsed[i];
                string name = maxGroup > 0
                    ? string.Create(CultureInfo.InvariantCulture, $"G{core.Group} Core {core.Index}")
                    : string.Create(CultureInfo.InvariantCulture, $"Core {core.Index}");
                result[i] = new CoreLoad(name, core.Percent);
            }

            return result;
        }
        catch
        {
            return Array.Empty<CoreLoad>();
        }
    }

    /// <summary>Chiude la query PDH: chiamato quando nessun widget richiede i core.</summary>
    public void Reset()
    {
        PdhQuery? query = _query;
        _query = null;
        _triedOpen = false;
        if (query != null)
        {
            try { query.Dispose(); } catch { }
        }
    }

    public void Dispose() => Reset();

    private void EnsureOpen()
    {
        if (_query != null || _triedOpen) return;
        _triedOpen = true;
        try
        {
            _query = PdhQuery.TryOpen(PrimaryCounter);
            if (_query == null) _query = PdhQuery.TryOpen(FallbackCounter);
        }
        catch
        {
            _query = null;
        }
    }

    private static int CoreIndex(string instance)
    {
        int comma = instance.LastIndexOf(',');
        string tail = comma >= 0 ? instance[(comma + 1)..] : instance;
        return int.TryParse(tail, NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) ? index : -1;
    }

    private static int GroupIndex(string instance)
    {
        int comma = instance.LastIndexOf(',');
        if (comma < 0) return 0;
        return int.TryParse(instance[..comma], NumberStyles.Integer, CultureInfo.InvariantCulture, out int group) &&
               group >= 0
            ? group
            : 0;
    }
}
