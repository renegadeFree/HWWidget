using System;

namespace HWWidgetNext.Ui;

/// <summary>
/// Piccolo helper per i dati di sola lettura mostrati dall'Hub (versione, URL fisso).
/// Isola l'accesso a UpdateService.CurrentText: se la proprietà non è disponibile
/// si ricade sulla versione dell'assembly, senza far fallire la pagina.
/// </summary>
public static class HubInfo
{
    /// <summary>URL fisso HTTPS: nessun input dell'utente entra nell'URL aperto.</summary>
    public const string DeepSeekPlatformUrl = "https://platform.deepseek.com/";

    public static string VersionText(AppController app)
    {
        try
        {
            string? fromService = app.Update.CurrentText;
            if (!string.IsNullOrWhiteSpace(fromService)) return fromService.Trim();
        }
        catch
        {
            // Versione del servizio non disponibile: si usa l'assembly.
        }
        try
        {
            var version = typeof(AppController).Assembly.GetName().Version;
            if (version != null) return $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
        }
        catch
        {
            // Nessuna versione leggibile: fallback fisso coerente con Directory.Build.props.
        }
        return "2.0.0";
    }
}
