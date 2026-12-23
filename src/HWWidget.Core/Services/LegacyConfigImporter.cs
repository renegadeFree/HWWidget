using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;

namespace HWWidgetNext.Services;

/// <summary>
/// Importazione esplicita delle sole impostazioni widget dalla vecchia HWWidget.
/// Non legge né copia keys.dat, backup o profili WebView: le credenziali vanno reinserite.
/// </summary>
public static class LegacyConfigImporter
{
    public sealed class LegacyDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public bool HasPos { get; set; }
        public string? Monitor { get; set; }
        public double OffX { get; set; }
        public double OffY { get; set; }
        public double Width { get; set; } = 360;
        public double Height { get; set; } = 170;
        public bool ShowNet { get; set; } = true;
        public bool ShowCpu { get; set; } = true;
        public bool ShowGpu { get; set; } = true;
        public bool ShowRam { get; set; } = true;
        public bool ShowDisk { get; set; } = true;
        public bool ShowAi { get; set; }
        public bool ShowDs { get; set; }
        public List<string>? AiProviders { get; set; }
        public Dictionary<string, double>? AiBudgets { get; set; }
        public bool ShowSecondary { get; set; } = true;
        public bool ShowTitle { get; set; }
        public List<string>? Order { get; set; }
        public string? Layout { get; set; }
        public string? GraphStyleName { get; set; }
        public string? Theme { get; set; }
        public string? Backdrop { get; set; }
        public double PanelOpacity { get; set; } = 0.45;
        public double TextScale { get; set; } = 1;
        public double RowScale { get; set; } = 1;
        public double UiScale { get; set; } = 1;
        public Dictionary<string, string>? Colors { get; set; }
        public double GraphWidthScale { get; set; } = 1;
        public double GraphHeightScale { get; set; } = 1;
        public int GraphSeconds { get; set; } = 60;
        public double IntervalSeconds { get; set; } = 1;
        public bool Topmost { get; set; } = true;
        public bool KeepOnDesktop { get; set; }
        public bool Locked { get; set; }
        public bool ClickThrough { get; set; }
        public bool Closed { get; set; }
        public bool SoftwareRender { get; set; } = true;
    }

    public sealed record ImportResult(int Imported, int Skipped, IReadOnlyList<string> Messages);

    public static string DefaultLegacyDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HWWidget");

    public static WidgetConfig? Convert(LegacyDto old, string id)
    {
        var c = new WidgetConfig
        {
            Id = id,
            Name = old.Name ?? "",
            HasPosition = old.HasPos,
            Monitor = old.Monitor,
            OffsetX = old.OffX,
            OffsetY = old.OffY,
            Width = old.Width,
            Height = old.Height,
            ShowNetwork = old.ShowNet,
            ShowCpu = old.ShowCpu,
            ShowGpu = old.ShowGpu,
            ShowRam = old.ShowRam,
            ShowDisk = old.ShowDisk,
            ShowAi = old.ShowAi,
            ShowDeepSeek = old.ShowDs,
            ShowSecondary = old.ShowSecondary,
            ShowTitle = old.ShowTitle,
            AiProviders = old.AiProviders ?? ["deepseek", "openai", "anthropic"],
            AiBudgets = old.AiBudgets ?? new(),
            Order = old.Order ?? new(),
            Layout = (old.Layout ?? "").ToLowerInvariant() switch
            {
                "cards" => WidgetLayout.Cards,
                "tiles" => WidgetLayout.Tiles,
                "panel" => WidgetLayout.Panel,
                "panelgraph" => WidgetLayout.PanelGraph,
                _ => WidgetLayout.Rows,
            },
            GraphStyle = (old.GraphStyleName ?? "").ToLowerInvariant() switch
            {
                "line" => GraphStyle.Line,
                "bars" => GraphStyle.Bars,
                "step" => GraphStyle.Step,
                _ => GraphStyle.Area,
            },
            Theme = (old.Theme ?? "").ToLowerInvariant() switch
            {
                "dark" => AppTheme.Dark,
                "light" => AppTheme.Light,
                _ => AppTheme.System,
            },
            Backdrop = (old.Backdrop ?? "").ToLowerInvariant() switch
            {
                "mica" => BackdropKind.Mica,
                "micaalt" => BackdropKind.MicaAlt,
                "acrylic" => BackdropKind.Acrylic,
                "none" => BackdropKind.None,
                _ => BackdropKind.Blur,
            },
            PanelOpacity = old.PanelOpacity,
            TextScale = old.TextScale,
            RowScale = old.RowScale,
            UiScale = old.UiScale,
            Colors = old.Colors ?? new(),
            GraphWidthScale = old.GraphWidthScale,
            GraphHeightScale = old.GraphHeightScale,
            GraphSeconds = old.GraphSeconds,
            IntervalSeconds = old.IntervalSeconds,
            Topmost = old.Topmost,
            KeepOnDesktop = old.KeepOnDesktop,
            Locked = old.Locked,
            ClickThrough = old.ClickThrough,
            Closed = old.Closed,
            SoftwareRender = old.SoftwareRender,
        };
        return c.Sanitized();
    }

    public static ImportResult Import(AppPaths paths, string? legacyDir = null, bool force = false)
    {
        string source = string.IsNullOrWhiteSpace(legacyDir) ? DefaultLegacyDir : Path.GetFullPath(legacyDir);
        var messages = new List<string>();
        int imported = 0, skipped = 0;
        if (!Directory.Exists(source))
        {
            messages.Add("Cartella legacy non trovata: " + source);
            return new ImportResult(0, 0, messages);
        }
        var files = new List<(string File, string Id)>();
        foreach (var file in Directory.EnumerateFiles(source, "settings*.json"))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)) continue;
            string id = name == "settings.json" ? "main"
                : name.StartsWith("settings-", StringComparison.Ordinal) ? name["settings-".Length..^5] : "";
            if (!AppPaths.IsValidWidgetId(id)) { skipped++; messages.Add("Ignorato file non riconosciuto: " + name); continue; }
            files.Add((file, id));
        }
        files.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
        var store = new SettingsStore(paths);
        var existing = store.UsedIds();
        if (existing.Count > 0 && !force)
        {
            messages.Add($"La cartella dati contiene già {existing.Count} widget: usa --force per sovrascrivere, oppure sposta la cartella dati.");
            return new ImportResult(0, files.Count, messages);
        }
        foreach (var (file, id) in files)
        {
            try
            {
                var bytes = AtomicFile.ReadAllBytesLimited(file, SettingsStore.MaxConfigBytes);
                var old = Serialize.FromJson<LegacyDto>(System.Text.Encoding.UTF8.GetString(bytes));
                if (old == null) { skipped++; messages.Add("File illeggibile ignorato: " + Path.GetFileName(file)); continue; }
                var cfg = Convert(old, id);
                if (cfg == null) { skipped++; messages.Add("Configurazione non convertibile: " + id); continue; }
                store.Save(cfg);
                imported++;
                messages.Add($"Importato {id} ({cfg.DisplayName})");
            }
            catch (Exception ex)
            {
                skipped++;
                messages.Add($"Saltato {id}: {ex.GetType().Name}");
            }
        }
        messages.Add("Chiavi, token e profilo WebView NON sono stati copiati: reinseriscili in Hub → Impostazioni app.");
        return new ImportResult(imported, skipped, messages);
    }
}
