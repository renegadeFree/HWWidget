using System;
using Microsoft.Win32;

namespace HWWidgetNext.Services;

/// <summary>
/// Autostart per-utente, sempre esplicito. Nessuna "auto-correzione" silenziosa del
/// registro: il percorso viene scritto solo quando l'utente attiva l'opzione.
/// </summary>
public sealed class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _valueName;

    public StartupService(string valueName = AppPaths.RunValueName) => _valueName = valueName;

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
                return key?.GetValue(_valueName) is string value && value.Length > 0;
            }
            catch { return false; }
        }
    }

    public void Set(bool enabled, string executablePath)
    {
        if (enabled && string.IsNullOrWhiteSpace(executablePath))
            throw new ArgumentException("Percorso eseguibile mancante", nameof(executablePath));
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? throw new InvalidOperationException("Chiave di avvio automatico non accessibile");
        if (enabled)
        {
            string full = System.IO.Path.GetFullPath(executablePath);
            key.SetValue(_valueName, "\"" + full + "\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }
}
