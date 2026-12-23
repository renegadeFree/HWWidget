using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using HWWidgetNext.Infrastructure;

namespace HWWidgetNext.Models;

[JsonConverter(typeof(JsonStringEnumConverter<WidgetLayout>))]
public enum WidgetLayout { Rows, Cards, Tiles, Panel, PanelGraph }

[JsonConverter(typeof(JsonStringEnumConverter<GraphStyle>))]
public enum GraphStyle { Area, Line, Bars, Step }

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
public enum AppTheme { System, Dark, Light }

[JsonConverter(typeof(JsonStringEnumConverter<BackdropKind>))]
public enum BackdropKind { Blur, Mica, MicaAlt, Acrylic, None }

/// <summary>
/// Configurazione di un widget (schema 2). Ogni proprietà viene normalizzata da
/// <see cref="Sanitized"/>: input manuale, JSON corrotto o versioni future non devono
/// poter produrre finestre inutilizzabili o valori fuori scala.
/// </summary>
public sealed class WidgetConfig
{
    public const int CurrentSchema = 2;
    public const double DefaultWidth = 360;
    public const double DefaultHeight = 170;
    public const double MinWidth = 140;
    public const double MinHeight = 70;

    public static readonly string[] ElementKeys = ["net", "cpu", "gpu", "ram", "disk", "ai", "ds"];
    public static readonly string[] ProviderKeys = ["deepseek", "openai", "anthropic"];
    public static readonly string[] ColorKeys = ["cpu", "gpu", "ram", "disk", "net", "ds"];
    public static readonly int[] GraphSecondsOptions = [30, 60, 120, 180, 300, 600];
    public static readonly double[] IntervalOptions = [0.5, 1, 2];
    public static readonly string[] DefaultRowOrder = ["net", "cpu", "gpu", "ram", "disk", "ai", "ds"];
    public static readonly string[] DefaultPanelOrder = ["cpu", "gpu", "ram", "disk", "net", "ai", "ds"];

    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = "main";
    public string Name { get; set; } = "";

    public bool HasPosition { get; set; }
    public string? Monitor { get; set; }
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Width { get; set; } = DefaultWidth;
    public double Height { get; set; } = DefaultHeight;

    public bool ShowNetwork { get; set; } = true;
    public bool ShowCpu { get; set; } = true;
    public bool ShowGpu { get; set; } = true;
    public bool ShowRam { get; set; } = true;
    public bool ShowDisk { get; set; } = true;
    public bool ShowAi { get; set; }
    public bool ShowDeepSeek { get; set; }
    public bool ShowSecondary { get; set; } = true;
    public bool ShowTitle { get; set; }

    public List<string> AiProviders { get; set; } = ["deepseek", "openai", "anthropic"];
    public Dictionary<string, double> AiBudgets { get; set; } = new();
    public List<string> Order { get; set; } = new();

    public WidgetLayout Layout { get; set; } = WidgetLayout.Rows;
    public GraphStyle GraphStyle { get; set; } = GraphStyle.Area;
    public AppTheme Theme { get; set; } = AppTheme.System;
    public BackdropKind Backdrop { get; set; } = BackdropKind.Blur;
    public double PanelOpacity { get; set; } = 0.45;
    public double TextScale { get; set; } = 1;
    public double RowScale { get; set; } = 1;
    public double UiScale { get; set; } = 1;

    public Dictionary<string, string> Colors { get; set; } = new();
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

    [JsonIgnore]
    public bool IsPanelLayout => Layout is WidgetLayout.Panel or WidgetLayout.PanelGraph;

    /// <summary>Elementi visibili nell'ordine scelto; i nuovi elementi non ordinati vanno in coda.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Elements
    {
        get
        {
            var visible = new List<string>(8);
            if (ShowNetwork) visible.Add("net");
            if (ShowCpu) visible.Add("cpu");
            if (ShowGpu) visible.Add("gpu");
            if (ShowRam) visible.Add("ram");
            if (ShowDisk) visible.Add("disk");
            if (ShowAi) visible.Add("ai");
            if (ShowDeepSeek) visible.Add("ds");

            IReadOnlyList<string> basis = Order.Count > 0
                ? Order
                : (IsPanelLayout ? DefaultPanelOrder : DefaultRowOrder);
            var ordered = new List<string>(visible.Count);
            foreach (var key in basis)
                if (visible.Contains(key) && !ordered.Contains(key)) ordered.Add(key);
            foreach (var key in visible)
                if (!ordered.Contains(key)) ordered.Add(key);
            return ordered;
        }
    }

    [JsonIgnore]
    public string DisplayName
    {
        get
        {
            string chosen = (Name ?? "").Trim();
            if (chosen.Length > 0) return chosen;
            var visible = Elements;
            if (visible.Count == 0) return "VUOTO";
            if (ShowNetwork && ShowCpu && ShowGpu && ShowRam && ShowDisk && !ShowAi && !ShowDeepSeek) return "TUTTO";
            var labels = new List<string>();
            foreach (var (key, label) in new[]
                     {
                         ("cpu", "CPU"), ("gpu", "GPU"), ("ram", "RAM"), ("disk", "DISCO"),
                         ("net", "RETE"), ("ai", "AI"), ("ds", "DEEPSEEK"),
                     })
                if (visible.Contains(key)) labels.Add(label);
            return string.Join("+", labels);
        }
    }

    public string ColorOf(string element) =>
        Colors != null && Colors.TryGetValue(element, out var v) && v != "auto" ? v : "auto";

    public double AiBudget(string provider) =>
        AiBudgets != null && AiBudgets.TryGetValue(provider, out var v) && v > 0 ? v : 0;

    public void MoveElement(string key, int delta)
    {
        var order = Elements.ToList();
        int i = order.IndexOf(key);
        int j = i + delta;
        if (i < 0 || j < 0 || j >= order.Count) return;
        (order[i], order[j]) = (order[j], order[i]);
        Order = order;
    }

    public void SetElementVisible(string key, bool on)
    {
        switch (key)
        {
            case "net": ShowNetwork = on; break;
            case "cpu": ShowCpu = on; break;
            case "gpu": ShowGpu = on; break;
            case "ram": ShowRam = on; break;
            case "disk": ShowDisk = on; break;
            case "ai": ShowAi = on; break;
            case "ds": ShowDeepSeek = on; break;
        }
    }

    public bool IsElementVisible(string key) => key switch
    {
        "net" => ShowNetwork,
        "cpu" => ShowCpu,
        "gpu" => ShowGpu,
        "ram" => ShowRam,
        "disk" => ShowDisk,
        "ai" => ShowAi,
        "ds" => ShowDeepSeek,
        _ => false,
    };

    public WidgetConfig Clone() => Serialize.FromJson<WidgetConfig>(Serialize.ToJson(this)) ?? new WidgetConfig { Id = Id };

    /// <summary>Normalizza sul posto e restituisce l'istanza, per uso fluente.</summary>
    public WidgetConfig Sanitized()
    {
        Schema = CurrentSchema;
        if (!AppPaths.IsValidWidgetId(Id)) Id = "main";
        Name = CleanText(Name, 64);
        Monitor = string.IsNullOrWhiteSpace(Monitor) ? null : CleanText(Monitor, 64);

        Width = Finite(Width, DefaultWidth, MinWidth, 4000);
        Height = Finite(Height, DefaultHeight, MinHeight, 2000);
        OffsetX = Finite(OffsetX, 0, -100_000, 100_000);
        OffsetY = Finite(OffsetY, 0, -100_000, 100_000);

        PanelOpacity = Finite(PanelOpacity, 0.45, 0, 1);
        TextScale = Finite(TextScale, 1, 0.6, 2.2);
        RowScale = Finite(RowScale, 1, 0.6, 3);
        UiScale = Finite(UiScale, 1, 0.5, 2.5);
        GraphWidthScale = Finite(GraphWidthScale, 1, 0.3, 4);
        GraphHeightScale = Finite(GraphHeightScale, 1, 0.4, 3);
        if (!GraphSecondsOptions.Contains(GraphSeconds)) GraphSeconds = 60;
        if (!IntervalOptions.Contains(IntervalSeconds)) IntervalSeconds = 1;
        if (!Enum.IsDefined(Layout)) Layout = WidgetLayout.Rows;
        if (!Enum.IsDefined(GraphStyle)) GraphStyle = GraphStyle.Area;
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(Backdrop)) Backdrop = BackdropKind.Blur;

        Colors ??= new Dictionary<string, string>();
        foreach (var key in Colors.Keys.ToList())
        {
            if (!ColorKeys.Contains(key, StringComparer.Ordinal) || Colors[key] is not { } value || !IsValidColor(value))
                Colors.Remove(key);
        }

        Order ??= new List<string>();
        Order = Order.Where(k => k is not null && ElementKeys.Contains(k, StringComparer.Ordinal))
                     .Distinct(StringComparer.Ordinal).ToList();

        AiProviders ??= new List<string>();
        AiProviders = AiProviders.Where(p => p is not null && ProviderKeys.Contains(p, StringComparer.Ordinal))
                                 .Distinct(StringComparer.Ordinal).ToList();

        AiBudgets ??= new Dictionary<string, double>();
        foreach (var key in AiBudgets.Keys.ToList())
        {
            double value = AiBudgets[key];
            if (!ProviderKeys.Contains(key, StringComparer.Ordinal) || !double.IsFinite(value) || value < 0 || value > 1_000_000)
                AiBudgets.Remove(key);
        }

        if (!ShowNetwork && !ShowCpu && !ShowGpu && !ShowRam && !ShowDisk && !ShowAi && !ShowDeepSeek)
            ShowCpu = true;
        return this;
    }

    public static bool IsValidColor(string? v) =>
        v == "auto" || (v is { Length: 7 } && v[0] == '#' && v.Skip(1).All(Uri.IsHexDigit));

    internal static double Finite(double value, double fallback, double min, double max) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    internal static string CleanText(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var chars = value.Where(c => !char.IsControl(c)).Take(max).ToArray();
        return new string(chars).Trim();
    }
}
