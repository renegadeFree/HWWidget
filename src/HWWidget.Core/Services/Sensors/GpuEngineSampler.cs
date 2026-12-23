using System;
using System.Collections.Generic;
using System.Globalization;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services.Sensors;

/// <summary>
/// Utilizzo per engine GPU dai contatori Windows (<c>\GPU Engine(*)\Utilization Percentage</c>),
/// aggregato per tipo e indice engine. La query PDH viene aperta solo quando il dettaglio
/// è richiesto e chiusa da <see cref="Reset"/> quando non serve più.
/// </summary>
public sealed class GpuEngineSampler : IDisposable
{
    private const string CounterPath = @"\GPU Engine(*)\Utilization Percentage";

    private PdhQuery? _query;
    private bool _triedOpen;

    /// <summary>Una lettura per engine; lista nuova a ogni chiamata (immutabile dopo la pubblicazione).</summary>
    public IReadOnlyList<EngineLoad> Sample()
    {
        EnsureOpen();
        PdhQuery? query = _query;
        if (query == null) return Array.Empty<EngineLoad>();

        try
        {
            if (!query.Collect()) return Array.Empty<EngineLoad>();
            List<PdhCounterRow> rows = PdhQuery.ReadArray(query.Counter(0));
            if (rows.Count == 0) return Array.Empty<EngineLoad>();

            var sums = new Dictionary<(string Type, int Index), double>();
            for (int i = 0; i < rows.Count; i++)
            {
                var (type, index) = ParseEngine(rows[i].Name);
                if (type.Length == 0) continue;
                var key = (type, index);
                sums[key] = sums.TryGetValue(key, out double previous) ? previous + rows[i].Value : rows[i].Value;
            }

            if (sums.Count == 0) return Array.Empty<EngineLoad>();
            var result = new List<EngineLoad>(sums.Count);
            foreach (var entry in sums)
            {
                string name = entry.Key.Index >= 0
                    ? $"{Friendly(entry.Key.Type)} {entry.Key.Index}"
                    : Friendly(entry.Key.Type);
                result.Add(new EngineLoad(name, Math.Clamp(entry.Value, 0, 100)));
            }

            result.Sort(static (a, b) =>
            {
                int order = EngineOrder(a.Name).CompareTo(EngineOrder(b.Name));
                return order != 0 ? order : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return result;
        }
        catch
        {
            return Array.Empty<EngineLoad>();
        }
    }

    /// <summary>Chiude la query PDH: viene chiamato quando nessun widget richiede gli engine.</summary>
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
        try { _query = PdhQuery.TryOpen(CounterPath); }
        catch { _query = null; }
    }

    private static (string Type, int Index) ParseEngine(string instance)
    {
        string type = "";
        int index = -1;
        int marker = instance.IndexOf("engtype_", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            string rest = instance[(marker + 8)..].Trim();
            int end = rest.LastIndexOf(' ');
            if (end > 0 && int.TryParse(rest[(end + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out int typeIndex))
            {
                type = rest[..end];
                index = typeIndex;
            }
            else
            {
                end = rest.LastIndexOf('_');
                if (end > 0 && int.TryParse(rest[(end + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out typeIndex))
                {
                    type = rest[..end];
                    index = typeIndex;
                }
                else
                {
                    type = rest;
                }
            }

            type = new string(FilterLettersAndDigits(type));
        }

        return (type.ToLowerInvariant(), index);
    }

    private static char[] FilterLettersAndDigits(string value)
    {
        var chars = new List<char>(value.Length);
        foreach (char c in value)
            if (char.IsLetterOrDigit(c)) chars.Add(c);
        return chars.ToArray();
    }

    private static string Friendly(string type) => type.ToLowerInvariant() switch
    {
        "3d" => "3D",
        "compute" => "Compute",
        "copy" => "Copy",
        "videodecode" => "Video Decode",
        "videoencode" => "Video Encode",
        "videoprocessing" => "Video Processing",
        "videojpeg" => "Video JPEG",
        "videocodec" => "Video Codec",
        "security" => "Security",
        "timer" => "Timer",
        "highprioritycompute" => "High Priority Compute",
        "highpriority3d" => "High Priority 3D",
        "legacyoverlay" => "Legacy Overlay",
        "ofa" => "OFA",
        "vr" => "VR",
        _ => type,
    };

    private static int EngineOrder(string name) => name switch
    {
        var n when n.StartsWith("3D", StringComparison.OrdinalIgnoreCase) => 0,
        var n when n.StartsWith("Compute", StringComparison.OrdinalIgnoreCase) => 1,
        var n when n.StartsWith("Copy", StringComparison.OrdinalIgnoreCase) => 2,
        var n when n.StartsWith("High Priority Compute", StringComparison.OrdinalIgnoreCase) => 3,
        var n when n.StartsWith("High Priority 3D", StringComparison.OrdinalIgnoreCase) => 4,
        var n when n.StartsWith("Video Decode", StringComparison.OrdinalIgnoreCase) => 5,
        var n when n.StartsWith("Video Encode", StringComparison.OrdinalIgnoreCase) => 6,
        var n when n.StartsWith("Video Processing", StringComparison.OrdinalIgnoreCase) => 7,
        var n when n.StartsWith("Video JPEG", StringComparison.OrdinalIgnoreCase) => 8,
        var n when n.StartsWith("Video Codec", StringComparison.OrdinalIgnoreCase) => 9,
        var n when n.StartsWith("Security", StringComparison.OrdinalIgnoreCase) => 10,
        var n when n.StartsWith("Timer", StringComparison.OrdinalIgnoreCase) => 11,
        var n when n.StartsWith("OFA", StringComparison.OrdinalIgnoreCase) => 12,
        var n when n.StartsWith("VR", StringComparison.OrdinalIgnoreCase) => 13,
        var n when n.StartsWith("Legacy Overlay", StringComparison.OrdinalIgnoreCase) => 14,
        _ => 20,
    };
}
