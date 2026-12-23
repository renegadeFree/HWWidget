using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace HWWidgetNext;

/// <summary>
/// Percorsi per-utente del fork. Tutto vive sotto %LOCALAPPDATA%\HWWidgetNext:
/// nessun file viene condiviso con la vecchia installazione HWWidget.
/// </summary>
public sealed class AppPaths
{
    public const string ProductName = "HW Widget Next";
    public const string RunValueName = "HWWidgetNext";
    public const string InstallFolderName = "HWWidgetNext";

    public string DataDir { get; }

    public string WidgetsDir => Path.Combine(DataDir, "widgets");
    public string SecretsFile => Path.Combine(DataDir, "secrets.dat");
    public string PreferencesFile => Path.Combine(DataDir, "preferences.json");
    public string LanguageFile => Path.Combine(DataDir, "language.txt");
    public string UpdateDir => Path.Combine(DataDir, "updates");
    public string ReportDir => Path.Combine(DataDir, "reports");

    private AppPaths(string dataDir)
    {
        DataDir = Path.GetFullPath(dataDir);
    }

    public static AppPaths Default =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HWWidgetNext"));

    /// <summary>Risolve --data-dir (usato dai test e da installazioni isolate).</summary>
    public static AppPaths Resolve(string[] args, string? overrideDir = null)
    {
        string? dir = overrideDir;
        for (int i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], "--data-dir", StringComparison.OrdinalIgnoreCase)) continue;
            if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                throw new ArgumentException("--data-dir richiede un percorso");
            dir = args[i + 1];
        }
        var p = string.IsNullOrWhiteSpace(dir) ? Default : new AppPaths(dir);
        p.EnsureDataDir();
        return p;
    }

    public void EnsureDataDir()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(WidgetsDir);
    }

    public static bool IsValidWidgetId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 32 &&
        System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9][A-Za-z0-9_-]*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public string WidgetFile(string id)
    {
        if (!IsValidWidgetId(id)) throw new ArgumentException("ID widget non valido", nameof(id));
        string name = id == "main" ? "settings.json" : $"settings-{id}.json";
        return Contained(Path.Combine(WidgetsDir, name));
    }

    public string WidgetBackupFile(string id) => WidgetFile(id) + ".bak";

    public string Contained(string path)
    {
        string full = Path.GetFullPath(path);
        string root = Path.GetFullPath(WidgetsDir) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Percorso fuori dalla cartella dati");
        return full;
    }

    /// <summary>
    /// Chiave per mutex/evento: dipende da utente e data dir, così un'istanza di test
    /// non interferisce con quella reale e nomi diversi non collidono.
    /// </summary>
    public string InstanceKey
    {
        get
        {
            string sid = "";
            try { sid = WindowsIdentity.GetCurrent().User?.Value ?? ""; } catch { }
            string raw = sid + "|" + Path.GetFullPath(DataDir).ToUpperInvariant();
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..16];
        }
    }
}
