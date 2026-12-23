using System;
using System.Collections.Generic;
using System.Linq;

namespace HWWidgetNext.Models;

public sealed record WidgetPreset(
    string? Key,
    string Label,
    string Glyph,
    string Description,
    WidgetLayout Layout,
    string[] Elements);

/// <summary>Unica fonte per tray, menu del widget e Hub: i preset non possono divergere.</summary>
public static class WidgetPresets
{
    public static readonly IReadOnlyList<WidgetPreset> All =
    [
        new(null, "TUTTO", "\uE7F4", "CPU, GPU, RAM, disco e rete in un unico pannello.",
            WidgetLayout.Rows, ["net", "cpu", "gpu", "ram", "disk"]),
        new("cpu", "CPU", "\uE950", "Utilizzo e frequenza della CPU.",
            WidgetLayout.Tiles, ["cpu"]),
        new("gpu", "GPU", "\uE7FC", "Utilizzo, temperatura e VRAM della scheda video.",
            WidgetLayout.Tiles, ["gpu"]),
        new("ram", "RAM", "\uE964", "Memoria utilizzata e frequenza.",
            WidgetLayout.Tiles, ["ram"]),
        new("net", "RETE", "\uE968", "Upload e download dell'adattatore attivo.",
            WidgetLayout.Rows, ["net"]),
        new("cpugpu", "CPU+GPU", "\uE9D9", "Due schede con i dati principali.",
            WidgetLayout.Cards, ["cpu", "gpu"]),
        new("ai", "AI", "\uE945", "Budget rimasto, budget consumato e token totali di DeepSeek, ChatGPT e Claude (solo numeri).",
            WidgetLayout.PanelGraph, ["ai"]),
        new("ds", "DEEPSEEK", "\uE9D2", "Saldo, spesa di oggi e del mese, token e cache hit per modello, con grafico giornaliero.",
            WidgetLayout.PanelGraph, ["ds"]),
    ];

    public static WidgetPreset? Find(string? key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.Ordinal));

    public static void Apply(WidgetConfig c, WidgetPreset preset)
    {
        c.Layout = preset.Layout;
        c.Name = preset.Label;
        foreach (var key in WidgetConfig.ElementKeys)
            c.SetElementVisible(key, preset.Elements.Contains(key, StringComparer.Ordinal));
        if (preset.Key is "ai" or "ds")
        {
            c.ShowTitle = false;
            c.PanelOpacity = 0.45;
        }
    }
}
