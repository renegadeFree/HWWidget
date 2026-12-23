using System;
using System.Globalization;
using System.Text.Json;

namespace HWWidgetNext.Services.Ai;

/// <summary>Letture JSON difensive condivise dai parser AI: tipi espliciti, numeri finiti, date UTC.</summary>
internal static class JsonRead
{
    public static string String(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? (v.GetString() ?? "")
            : "";

    /// <summary>Numero JSON o stringa numerica (cultura invariante); rifiuta NaN/Infinity.</summary>
    public static bool TryNumber(JsonElement e, out double value)
    {
        value = 0;
        if (e.ValueKind == JsonValueKind.Number)
            return e.TryGetDouble(out value) && double.IsFinite(value);
        if (e.ValueKind == JsonValueKind.String &&
            double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) &&
            double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }

    public static bool TryNumber(JsonElement obj, string name, out double value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v) && TryNumber(v, out value);
    }

    public static bool TryBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var v)) return false;
        if (v.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (v.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }

    /// <summary>Timestamp Unix in secondi (numero o stringa numerica) → data UTC.</summary>
    public static bool TryUnixSecondsDate(JsonElement e, out DateOnly date)
    {
        date = default;
        if (!TryNumber(e, out double seconds)) return false;
        if (seconds < -62135596800d || seconds > 253402300799d) return false;
        try
        {
            long whole = (long)Math.Floor(seconds);
            date = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(whole).UtcDateTime);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>Data RFC3339/ISO (con o senza orario) → data UTC; accetta anche "yyyy-MM-dd".</summary>
    public static bool TryDateText(JsonElement e, out DateOnly date)
    {
        date = default;
        if (e.ValueKind != JsonValueKind.String) return false;
        string s = (e.GetString() ?? "").Trim();
        if (s.Length == 0) return false;
        if (DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
        {
            date = DateOnly.FromDateTime(dto.UtcDateTime);
            return true;
        }
        return false;
    }
}
