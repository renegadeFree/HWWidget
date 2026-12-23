using System;
using System.Collections.Generic;
using System.Linq;
using HWWidgetNext.Models;

namespace HWWidgetNext.Ui;

/// <summary>Etichette e valori delle opzioni dell'Hub: un'unica fonte per UI, menu e test.</summary>
public static class HubOptions
{
    public static readonly IReadOnlyList<(WidgetLayout Value, string Label)> Layouts =
    [
        (WidgetLayout.Rows, "Righe compatte"),
        (WidgetLayout.Cards, "Card per elemento"),
        (WidgetLayout.Tiles, "Tessere"),
        (WidgetLayout.Panel, "Pannello (barre)"),
        (WidgetLayout.PanelGraph, "Pannello + grafici"),
    ];

    public static readonly IReadOnlyList<(AppTheme Value, string Label)> Themes =
    [
        (AppTheme.System, "Come Windows"),
        (AppTheme.Dark, "Scuro"),
        (AppTheme.Light, "Chiaro"),
    ];

    public static readonly IReadOnlyList<(BackdropKind Value, string Label)> Backdrops =
    [
        (BackdropKind.Blur, "Acrylic sfocato"),
        (BackdropKind.Mica, "Mica"),
        (BackdropKind.MicaAlt, "Mica Alt"),
        (BackdropKind.Acrylic, "Acrylic DWM"),
        (BackdropKind.None, "Pannello pieno"),
    ];

    public static readonly IReadOnlyList<(GraphStyle Value, string Label)> GraphStyles =
    [
        (GraphStyle.Area, "Area"),
        (GraphStyle.Line, "Linea"),
        (GraphStyle.Bars, "Barre"),
        (GraphStyle.Step, "Scalini"),
    ];

    public static readonly IReadOnlyList<(int Value, string Label)> Durations =
    [
        (30, "30 secondi"),
        (60, "1 minuto"),
        (180, "3 minuti"),
        (300, "5 minuti"),
        (600, "10 minuti"),
    ];

    public static readonly IReadOnlyList<(double Value, string Label)> Intervals =
    [
        (0.5, "0,5 s"),
        (1, "1 s"),
        (2, "2 s"),
    ];

    public static readonly IReadOnlyList<(int Value, string Label)> RefreshIntervals =
    [
        (5, "5 minuti"),
        (15, "15 minuti"),
        (60, "1 ora"),
        (180, "3 ore"),
    ];

    public sealed record MeterInfo(string Key, string Name, string Glyph, string ColorHelp, string ToggleHelp);

    public static readonly IReadOnlyList<MeterInfo> Meters =
    [
        new("cpu", "CPU", "\uE950", "Automatico = verde/ambra/rosso in base al valore.", "Utilizzo e frequenza della CPU."),
        new("gpu", "GPU", "\uE7FC", "Automatico = verde/ambra/rosso in base al valore.", "Utilizzo, temperatura e VRAM della GPU."),
        new("ram", "RAM", "\uE964", "Automatico = verde/ambra/rosso in base al valore.", "Memoria utilizzata e frequenza."),
        new("disk", "Disco", "\uEDA2", "Automatico = verde/ambra/rosso in base al valore.", "Lettura e scrittura del disco."),
        new("net", "Rete", "\uE968", "Automatico = colore predefinito del misuratore.", "Upload e download dell'adattatore attivo."),
        new("ds", "DeepSeek", "\uE9D2", "Automatico = colore predefinito del misuratore.", "Saldo, uso e spesa del mese."),
    ];

    public static MeterInfo Meter(string key) =>
        Meters.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.Ordinal))
        ?? new MeterInfo(key, key.ToUpperInvariant(), "\uE9D9", "Automatico = colore predefinito del misuratore.", "");

    public static string LayoutLabel(WidgetLayout layout) =>
        Layouts.FirstOrDefault(l => l.Value == layout).Label ?? layout.ToString();

    public static string LabelOf(IReadOnlyList<(int Value, string Label)> options, int value) =>
        options.FirstOrDefault(o => o.Value == value).Label ?? value.ToString();

    public static string LabelOf(IReadOnlyList<(double Value, string Label)> options, double value) =>
        options.FirstOrDefault(o => Math.Abs(o.Value - value) < 0.001).Label ?? value.ToString();
}
