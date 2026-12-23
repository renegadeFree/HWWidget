using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HWWidgetNext.Models;

namespace HWWidgetNext.Infrastructure;

/// <summary>Persistenza dei widget, validata e atomica. Nessun file di segreti passa di qui.</summary>
public sealed class SettingsStore
{
    public const int MaxConfigBytes = 256 * 1024;
    public const int MaxWidgets = 64;
    private readonly AppPaths _paths;
    private readonly object _gate = new();

    public SettingsStore(AppPaths paths) => _paths = paths;

    public WidgetConfig Load(string id)
    {
        if (!AppPaths.IsValidWidgetId(id)) throw new ArgumentException("ID widget non valido", nameof(id));
        WidgetConfig? cfg = null;
        try { cfg = Read(_paths.WidgetFile(id)); } catch { }
        if (cfg == null)
        {
            try { cfg = Read(_paths.WidgetBackupFile(id)); } catch { }
        }
        cfg ??= new WidgetConfig { Id = id };
        cfg.Id = id;
        return cfg.Sanitized();
    }

    private static WidgetConfig? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = AtomicFile.ReadAllBytesLimited(path, MaxConfigBytes);
        string json = System.Text.Encoding.UTF8.GetString(bytes);
        return Serialize.FromJson<WidgetConfig>(json);
    }

    public void Save(WidgetConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Sanitized();
        lock (_gate)
        {
            string file = _paths.WidgetFile(config.Id);
            string json = Serialize.ToJson(config);
            AtomicFile.WriteAllText(file, json, _paths.WidgetBackupFile(config.Id));
        }
    }

    public void Delete(string id)
    {
        if (!AppPaths.IsValidWidgetId(id)) return;
        lock (_gate)
        {
            try { File.Delete(_paths.WidgetFile(id)); } catch { }
            try { File.Delete(_paths.WidgetBackupFile(id)); } catch { }
        }
    }

    public IReadOnlyList<string> UsedIds()
    {
        var ids = new List<string>();
        try
        {
            if (!Directory.Exists(_paths.WidgetsDir)) return ids;
            foreach (var file in Directory.EnumerateFiles(_paths.WidgetsDir, "settings*.json*"))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string stem = name[..^5];
                string id = stem == "settings" ? "main"
                    : stem.StartsWith("settings-", StringComparison.Ordinal) ? stem["settings-".Length..] : "";
                if (AppPaths.IsValidWidgetId(id) && !ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                    ids.Add(id);
            }
            ids.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return ids;
    }

    public IReadOnlyList<string> OpenIds()
    {
        var open = new List<string>();
        foreach (var id in UsedIds())
        {
            try { if (!Load(id).Closed) open.Add(id); }
            catch { }
        }
        return open;
    }

    public IReadOnlyList<string> ClosedIds()
    {
        var closed = new List<string>();
        foreach (var id in UsedIds())
        {
            try { if (Load(id).Closed) closed.Add(id); }
            catch { }
        }
        return closed;
    }

    public string NewId()
    {
        var used = new HashSet<string>(UsedIds(), StringComparer.OrdinalIgnoreCase);
        for (int i = 2; i < 1000; i++)
        {
            string id = "w" + i;
            if (!used.Contains(id)) return id;
        }
        for (int attempt = 0; attempt < 20; attempt++)
        {
            string id = "w" + Guid.NewGuid().ToString("N")[..8];
            if (!used.Contains(id)) return id;
        }
        throw new InvalidOperationException("Impossibile generare un nuovo ID widget");
    }
}

public sealed class AppPreferences
{
    public int Schema { get; set; } = 1;
    public int RefreshMinutes { get; set; } = 15;
    public bool CheckUpdatesOnStartup { get; set; } = true;

    public void Normalize()
    {
        Schema = 1;
        if (RefreshMinutes is not (5 or 15 or 60 or 180)) RefreshMinutes = 15;
    }
}

public sealed class PreferencesStore
{
    private readonly AppPaths _paths;
    public PreferencesStore(AppPaths paths) => _paths = paths;

    public AppPreferences Load()
    {
        try
        {
            if (!File.Exists(_paths.PreferencesFile)) return new AppPreferences();
            var bytes = AtomicFile.ReadAllBytesLimited(_paths.PreferencesFile, 32 * 1024);
            return (Serialize.FromJson<AppPreferences>(System.Text.Encoding.UTF8.GetString(bytes)) ?? new AppPreferences())
                .Normalized();
        }
        catch { return new AppPreferences(); }
    }

    public void Save(AppPreferences prefs)
    {
        prefs.Normalize();
        AtomicFile.WriteAllText(_paths.PreferencesFile, Serialize.ToJson(prefs));
    }
}

internal static class PreferencesExtensions
{
    public static AppPreferences Normalized(this AppPreferences p) { p.Normalize(); return p; }
}
