using System;
using System.Globalization;
using HWWidgetNext.Models;

namespace HWWidgetNext.Ui;

/// <summary>
/// Validazione pura usata dai controlli dell'Hub (colori, budget, token).
/// Nessun I/O e nessun segreto conservato: gli errori non riportano mai i valori digitati.
/// </summary>
public static class HubValidation
{
    public const double MaxBudgetUsd = 1_000_000;

    /// <summary>Accetta #RRGGBB (o RRGGBB senza cancelletto) e restituisce la forma maiuscola.</summary>
    public static bool TryParseHexColor(string? input, out string hex)
    {
        hex = "";
        if (string.IsNullOrWhiteSpace(input)) return false;
        string t = input.Trim();
        if (t.StartsWith('#')) t = t[1..];
        if (t.Length != 6) return false;
        foreach (char c in t)
            if (!Uri.IsHexDigit(c)) return false;
        hex = "#" + t.ToUpperInvariant();
        return true;
    }

    /// <summary>Scelta del colore di un misuratore: "auto" (o vuoto) oppure #RRGGBB normalizzato.</summary>
    public static bool TryParseColorChoice(string? input, out string value)
    {
        value = "auto";
        if (string.IsNullOrWhiteSpace(input)) return true;
        string t = input.Trim();
        if (t.Equals("auto", StringComparison.OrdinalIgnoreCase)) { value = "auto"; return true; }
        if (TryParseHexColor(t, out string hex)) { value = hex; return true; }
        return false;
    }

    /// <summary>
    /// Budget mensile in USD: vuoto = 0 (non impostato), numeri finiti tra 0 e 1.000.000.
    /// Accetta sia la virgola sia il punto come separatore decimale.
    /// </summary>
    public static bool TryParseBudget(string? input, out double value)
    {
        value = 0;
        string t = (input ?? "").Trim().Replace(',', '.');
        if (t.Length == 0) { value = 0; return true; }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
        if (!double.IsFinite(v) || v < 0 || v > MaxBudgetUsd) return false;
        value = Math.Round(v, 2);
        return true;
    }

    /// <summary>Il token di sessione DeepSeek non deve mai coincidere con la API key.</summary>
    public static bool TokenEqualsApiKey(string? apiKey, string? usageToken)
    {
        string a = AiSecrets.NormalizeSecret(apiKey);
        string t = AiSecrets.NormalizeToken(usageToken);
        return a.Length > 0 && t.Length > 0 && string.Equals(a, t, StringComparison.Ordinal);
    }
}
