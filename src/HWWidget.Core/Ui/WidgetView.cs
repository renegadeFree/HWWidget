using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using HWWidgetNext.Ui.WidgetParts;

namespace HWWidgetNext.Ui;

/// <summary>
/// Vista persistente di un widget. L'albero viene creato una sola volta; <see cref="Bind"/>
/// aggiorna testi, barre, colori e serie in place, senza ricostruire i controlli. Un cambio
/// di layout o di struttura richiede una nuova istanza (la shell la ricrea passando lo
/// stesso <see cref="WidgetSeriesStore"/>).
/// </summary>
public sealed class WidgetView : IDisposable
{
    private static readonly Color DsAccent = Color.FromRgb(0x4D, 0x6B, 0xFE);
    private static readonly Color DsHit = Color.FromRgb(0x30, 0xC4, 0x7A);
    private static readonly Color DsOut = Color.FromRgb(0xA8, 0x55, 0xF7);
    private static readonly Color DsAccentLight = Color.FromRgb(0x3B, 0x55, 0xD9);
    private static readonly Color DsHitLight = Color.FromRgb(0x1B, 0x8A, 0x53);
    private static readonly Color DsOutLight = Color.FromRgb(0x7E, 0x3B, 0xD1);
    private const int DsMaxModels = 3;
    private const string EmptyValue = "n/d";
    private const string WaitingValue = "in attesa…";
    private const string DsHint = "token di utilizzo non impostato o non valido · Hub → Impostazioni app";

    private static class DsGlyph
    {
        public const string Money = "\uE8C7";
        public const string Sun = "\uE706";
        public const string Calendar = "\uE787";
        public const string Trend = "\uE9D2";
        public const string Model = "\uE945";
    }

    private readonly WidgetConfig _c;
    private readonly Palette _p;
    private readonly WidgetSeriesStore _series;
    private readonly double _ts;
    private readonly double _rs;
    private readonly double _u;
    private readonly double _fit;
    private readonly double _extraGraphHeight;
    private readonly FrameworkElement _root;
    private readonly List<Action<SensorSnapshot, bool>> _binders = new();
    private readonly List<DetailPopup> _details = new();
    private readonly List<DsModelSlot> _dsSlots = new();
    private int _graphs;
    private bool _disposed;
    private SensorSnapshot _lastSnapshot = SensorSnapshot.Empty(DateTime.UnixEpoch);
    private DispatcherTimer? _refreshTimer;
    private Button? _refreshButton;
    private DetailPopup? _activeDetail;
    private DetailPopup? _lastClosedDetail;
    private long _lastDetailClosedAt;

    private double RowGap => 14 * _u * _rs;
    private double CardPad => 12 * _u;
    private double CardBottom => 4 * _u * _rs;
    private double GraphClearance => 3 * _fit;
    private Color DsAccentColor => _c.ColorOf("ds") != "auto" ? ColorUtil.FromHex(_c.ColorOf("ds"), DsAccent) : DsAccent;
    private Color DsAccentTextColor => _c.ColorOf("ds") != "auto" ? ColorUtil.FromHex(_c.ColorOf("ds"), DsAccent) : (_p.IsLight ? DsAccentLight : DsAccent);
    private Color DsHitTextColor => _p.IsLight ? DsHitLight : DsHit;
    private Color DsOutTextColor => _p.IsLight ? DsOutLight : DsOut;

    public FrameworkElement Root => _root;
    public int GraphCount => _graphs;

    public event Action? RefreshRequested;
    public event Action<DetailKind, bool>? DetailDemandChanged;

    public WidgetView(WidgetConfig config, Palette palette, WidgetSeriesStore series,
        double widthDip, double fit = 1, double extraGraphHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(series);
        _c = config;
        _p = palette;
        _series = series;
        if (!double.IsFinite(widthDip) || widthDip < 1) widthDip = 1;
        _fit = double.IsFinite(fit) && fit > 0 ? fit : 1;
        _extraGraphHeight = double.IsFinite(extraGraphHeight) ? Math.Max(0, extraGraphHeight) : 0;
        _ts = config.TextScale * config.UiScale * _fit;
        _rs = config.RowScale * config.UiScale * _fit;
        _u = PanelUnit(config, widthDip) * _fit;

        _root = config.Layout switch
        {
            WidgetLayout.Cards => BuildCards(),
            WidgetLayout.Tiles => BuildTiles(),
            WidgetLayout.Panel => BuildPanel(false),
            WidgetLayout.PanelGraph => BuildPanel(true),
            _ => BuildRows(),
        };
    }

    private static double PanelUnit(WidgetConfig c, double widthDip)
        => Math.Clamp(widthDip / 211.0, 0.62, 2.4) * c.TextScale * c.UiScale;

    public void Bind(SensorSnapshot snapshot, bool pushSamples = true)
    {
        if (_disposed) return;
        _lastSnapshot = snapshot;
        for (int i = 0; i < _binders.Count; i++) _binders[i](snapshot, pushSamples);
        for (int i = 0; i < _details.Count; i++)
            if (_details[i].IsOpen) _details[i].Update(snapshot);
    }

    public void Dispose()
    {
        if (_disposed) return;
        DetailPopup? active = _activeDetail;
        _activeDetail = null;
        if (active != null)
        {
            active.Close();
            if (active.Kind != DetailKind.None) DetailDemandChanged?.Invoke(active.Kind, false);
        }
        _disposed = true;
        if (_refreshTimer != null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTick;
            _refreshTimer = null;
        }
        _refreshButton = null;
        for (int i = 0; i < _details.Count; i++) _details[i].Dispose();
        _details.Clear();
        _dsSlots.Clear();
        _binders.Clear();
        RefreshRequested = null;
        DetailDemandChanged = null;
    }

    // ------------------------------------------------------------------ eventi

    private void OnRefreshClick(Button button)
    {
        if (_disposed) return;
        _refreshButton = button;
        button.SetCurrentValue(Control.ForegroundProperty, ColorUtil.Brush(_p.Text));
        RefreshRequested?.Invoke();
        if (_refreshTimer == null)
        {
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _refreshTimer.Tick += OnRefreshTick;
        }
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        if (_refreshTimer != null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= OnRefreshTick;
            _refreshTimer = null;
        }
        _refreshButton?.ClearValue(Control.ForegroundProperty);
        _refreshButton = null;
    }

    private void OnDetailOpenRequested(DetailPopup detail)
    {
        if (_disposed) return;
        if (detail.IsOpen)
        {
            detail.Close();
            return;
        }
        // Un clic sul pulsante che ha già aperto il popup lo chiude (StaysOpen=false) prima
        // che arrivi Click: evitiamo che lo stesso clic lo riapra subito.
        if (ReferenceEquals(detail, _lastClosedDetail) &&
            Environment.TickCount64 - _lastDetailClosedAt < 250)
        {
            _lastClosedDetail = null;
            return;
        }
        _lastClosedDetail = null;
        if (_activeDetail != null)
        {
            DetailPopup previous = _activeDetail;
            _activeDetail = null;
            previous.Close();
            if (previous.Kind != DetailKind.None) DetailDemandChanged?.Invoke(previous.Kind, false);
        }
        _activeDetail = detail;
        detail.Open(_lastSnapshot);
        if (detail.Kind != DetailKind.None) DetailDemandChanged?.Invoke(detail.Kind, true);
    }

    private void OnDetailClosed(DetailPopup detail)
    {
        if (_disposed) return;
        _lastClosedDetail = detail;
        _lastDetailClosedAt = Environment.TickCount64;
        if (ReferenceEquals(_activeDetail, detail))
        {
            _activeDetail = null;
            if (detail.Kind != DetailKind.None) DetailDemandChanged?.Invoke(detail.Kind, false);
        }
    }

    // ------------------------------------------------------------------ helper visivi

    private Border Surface(double radius, Color bg, Thickness pad, Thickness margin)
        => Surface(radius, ColorUtil.Brush(bg), pad, margin);

    private Border Surface(double radius, Brush bg, Thickness pad, Thickness margin)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(radius),
            Background = bg,
            Padding = pad,
            Margin = margin,
        };
        border.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0) return;
            var geo = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height), radius, radius);
            geo.Freeze();
            border.Clip = geo;
        };
        return border;
    }

    private TextBlock Txt(string text, double size, Color color, bool bold = false, bool mono = false,
        TextAlignment align = TextAlignment.Left)
    {
        TextBlock tb = mono
            ? Fx.Mono(text, size, ColorUtil.Brush(color), bold ? FontWeights.SemiBold : null, align)
            : Fx.Text(text, size, ColorUtil.Brush(color), bold ? FontWeights.SemiBold : null, align);
        tb.TextTrimming = TextTrimming.CharacterEllipsis;
        return tb;
    }

    private static Color LevelColor(Palette p, double value, bool isTemp) => isTemp
        ? value >= 80 ? p.Bad : value >= 60 ? p.Warn : p.Ok
        : value >= 85 ? p.Bad : value >= 60 ? p.Warn : p.Ok;

    private Color ElementColor(string element, Color fallback)
    {
        string hex = _c.ColorOf(element);
        return hex != "auto" ? ColorUtil.FromHex(hex, fallback) : fallback;
    }

    private Color MeterColor(string element, double percent, bool isTemp)
    {
        string hex = _c.ColorOf(element);
        return hex != "auto" ? ColorUtil.FromHex(hex, _p.Ok) : LevelColor(_p, percent, isTemp);
    }

    private static double FiniteNonNegative(double value)
        => double.IsFinite(value) && value > 0 ? value : 0;

    private Sparkline CreateGraph(string key, double baseHeight, double vMax, Color colorA, Color? colorB = null)
    {
        _graphs++;
        return new Sparkline
        {
            Series = _series.Get(key),
            WindowSeconds = _c.GraphSeconds,
            GraphStyle = _c.GraphStyle,
            VMax = vMax,
            StrokeA = ColorUtil.Brush(colorA),
            StrokeB = colorB.HasValue ? ColorUtil.Brush(colorB.Value) : Brushes.Transparent,
            BaselineBrush = ColorUtil.Brush(_p.Track),
            Height = Math.Max(6, baseHeight + _extraGraphHeight),
        };
    }

    private static string FirstNonEmpty(string? first, string? second)
    {
        if (!string.IsNullOrWhiteSpace(first)) return first!;
        if (!string.IsNullOrWhiteSpace(second)) return second!;
        return EmptyValue;
    }

    private static string NonEmptyOrNd(string? value)
        => string.IsNullOrWhiteSpace(value) ? EmptyValue : value!;

    // ------------------------------------------------------------------ lettura metriche

    private readonly record struct MetricLine(string Text, double Value, Color Color, bool AutoScale, bool Graph = true);

    private sealed class Readout
    {
        public string Main = "";
        public string Sub = "";
        public bool HasBar;
        public double Bar;
        public MetricLine[] Lines = Array.Empty<MetricLine>();
    }

    private Readout ReadoutFor(string element, SensorSnapshot s)
    {
        switch (element)
        {
            case "net":
            {
                double down = FiniteNonNegative(s.Network.DownBytesPerSecond);
                double up = FiniteNonNegative(s.Network.UpBytesPerSecond);
                double link = s.Network.LinkBitsPerSecond;
                bool linkKnown = double.IsFinite(link) && link > 0;
                Color cDown = ElementColor("net", _p.NetDown);
                Color cUp = ElementColor("net", _p.NetUp);
                var lines = new MetricLine[_c.ShowSecondary ? 3 : 2];
                lines[0] = new MetricLine("↓ " + Formats.Rate(down), down, cDown, true);
                lines[1] = new MetricLine("↑ " + Formats.Rate(up), up, cUp, true);
                if (_c.ShowSecondary)
                {
                    string linkText = "";
                    if (linkKnown)
                    {
                        string lr = Formats.LinkRate(link);
                        string adapter = s.Network.AdapterName ?? "";
                        linkText = string.IsNullOrWhiteSpace(adapter) ? lr : $"{lr} · {adapter}";
                    }
                    lines[2] = new MetricLine(linkText, 0, _p.TextDim, false, Graph: false);
                }
                return new Readout
                {
                    Main = Formats.Rate(down),
                    Sub = "↑ " + Formats.Rate(up),
                    HasBar = linkKnown,
                    Bar = linkKnown ? Math.Clamp(down * 8.0 / link, 0, 1) : 0,
                    Lines = lines,
                };
            }
            case "cpu":
            {
                double usage = double.IsFinite(s.Cpu.UsagePercent) ? Math.Clamp(s.Cpu.UsagePercent, 0, 100) : 0;
                Color cUse = ElementColor("cpu", _p.Cpu);
                Color cFreq = ElementColor("cpu", _p.Ram);
                string freq = s.Cpu.CurrentMhz > 0 && double.IsFinite(s.Cpu.CurrentMhz)
                    ? Formats.Gigahertz(s.Cpu.CurrentMhz)
                    : "";
                var lines = new MetricLine[_c.ShowSecondary ? 2 : 1];
                lines[0] = new MetricLine(Formats.Percent(usage, 0), usage, cUse, false);
                if (_c.ShowSecondary)
                    lines[1] = new MetricLine(freq, s.Cpu.CurrentMhz > 0 ? s.Cpu.CurrentMhz : 0, cFreq, true);
                return new Readout
                {
                    Main = Formats.Percent(usage, 0),
                    Sub = freq,
                    HasBar = true,
                    Bar = usage / 100.0,
                    Lines = lines,
                };
            }
            case "gpu":
            {
                if (!s.Gpu.Available)
                {
                    return new Readout
                    {
                        Main = EmptyValue,
                        Sub = "",
                        HasBar = false,
                        Lines = new[] { new MetricLine(EmptyValue, 0, _p.TextDim, false) },
                    };
                }
                double util = double.IsFinite(s.Gpu.UsagePercent) ? Math.Clamp(s.Gpu.UsagePercent, 0, 100) : 0;
                double used = FiniteNonNegative(s.Gpu.VramUsedGb);
                double total = FiniteNonNegative(s.Gpu.VramTotalGb);
                double vramPct = total > 0 ? Math.Clamp(used * 100.0 / total, 0, 100) : 0;
                string mem = Formats.Memory(used, total);
                string watts = Formats.Watts(s.Gpu.PowerW);
                Color cUse = ElementColor("gpu", _p.Gpu);
                Color cVram = ElementColor("gpu", _p.GpuAlt);
                Color cWatt = ElementColor("gpu", _p.Watt);
                var lines = new MetricLine[_c.ShowSecondary ? 3 : 2];
                lines[0] = new MetricLine(Formats.Percent(util, 0), util, cUse, false);
                lines[1] = new MetricLine(mem, vramPct, cVram, false);
                if (_c.ShowSecondary)
                    lines[2] = new MetricLine(watts, s.Gpu.PowerW, cWatt, true);
                return new Readout
                {
                    Main = Formats.Percent(util, 0),
                    Sub = _c.ShowSecondary ? $"{mem} · {watts}" : mem,
                    HasBar = true,
                    Bar = util / 100.0,
                    Lines = lines,
                };
            }
            case "ram":
            {
                double pct = double.IsFinite(s.Ram.UsagePercent) ? Math.Clamp(s.Ram.UsagePercent, 0, 100) : 0;
                string mem = Formats.Memory(FiniteNonNegative(s.Ram.UsedGb), FiniteNonNegative(s.Ram.TotalGb));
                string speed = s.Ram.SpeedText ?? "";
                Color cMem = ElementColor("ram", _p.Ram);
                Color cSpeed = ElementColor("ram", _p.NetDown);
                var lines = new MetricLine[_c.ShowSecondary ? 2 : 1];
                lines[0] = new MetricLine(mem, pct, cMem, false);
                if (_c.ShowSecondary)
                    lines[1] = new MetricLine(speed, 0, cSpeed, false, Graph: false);
                return new Readout
                {
                    Main = mem,
                    Sub = _c.ShowSecondary ? speed : "",
                    HasBar = true,
                    Bar = pct / 100.0,
                    Lines = lines,
                };
            }
            case "disk":
            {
                double read = FiniteNonNegative(s.Disk.ReadBytesPerSecond);
                double write = FiniteNonNegative(s.Disk.WriteBytesPerSecond);
                Color cRead = ElementColor("disk", _p.NetDown);
                Color cWrite = ElementColor("disk", _p.Watt);
                var lines = new[]
                {
                    new MetricLine("L " + Formats.Rate(read), read, cRead, true),
                    new MetricLine("S " + Formats.Rate(write), write, cWrite, true),
                };
                return new Readout
                {
                    Main = Formats.Rate(read),
                    Sub = "S " + Formats.Rate(write),
                    HasBar = false,
                    Lines = lines,
                };
            }
            default:
                return new Readout();
        }
    }

    private static string RowText(string element, Readout r) => element switch
    {
        "net" => "↓ " + r.Main + "  " + r.Sub,
        "disk" => "L " + r.Main + " · " + r.Sub,
        _ => r.Sub.Length > 0 ? r.Main + " · " + r.Sub : r.Main,
    };

    private static string ElGlyph(string el) => el switch
    {
        "net" => "\uE968",
        "cpu" => "\uE950",
        "gpu" => "\uE7FC",
        "disk" => "\uEDA2",
        "ai" => "\uE945",
        "ds" => "\uE9D2",
        _ => "\uE964",
    };

    private static DetailKind DetailKindOf(string element) => element switch
    {
        "cpu" => DetailKind.CpuCores,
        "gpu" => DetailKind.GpuEngines,
        "disk" => DetailKind.Volumes,
        "net" => DetailKind.Network,
        _ => DetailKind.None,
    };

    // ------------------------------------------------------------------ layout rows

    private StackPanel BuildRows()
    {
        var stack = new StackPanel();
        foreach (string el in _c.Elements)
        {
            if (el == "ai")
            {
                stack.Children.Add(BuildAiBlock(false));
                continue;
            }
            if (el == "ds")
            {
                var dsRow = new Grid { MinHeight = 30 * _rs, Background = Brushes.Transparent };
                dsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                dsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                TextBlock label = Txt(Loc.T("DEEPSEEK"), 10.5 * _ts, _p.TextDim, bold: true);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 10, 0);
                TextBlock value = Txt("—", 12.5 * _ts, _p.Text, mono: true);
                value.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(value, 1);
                dsRow.Children.Add(label);
                dsRow.Children.Add(value);
                _binders.Add((s, _) => WidgetUi.SetText(value, $"Saldo {DsSaldo(s)} · Speso {DsSpeso(s)}"));
                stack.Children.Add(dsRow);
                continue;
            }

            var grid = new Grid { MinHeight = 30 * _rs, Background = Brushes.Transparent };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.05, _c.GraphWidthScale), GridUnitType.Star) });

            TextBlock rowLabel = Txt(Loc.T(WidgetUi.ElementName(el)), 10.5 * _ts, _p.TextDim, bold: true);
            rowLabel.VerticalAlignment = VerticalAlignment.Center;
            rowLabel.Margin = new Thickness(0, 0, 10, 0);
            TextBlock rowValue = Txt("—", 12.5 * _ts, _p.Text, mono: true);
            rowValue.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(rowLabel, 0);
            Grid.SetColumn(rowValue, 1);
            grid.Children.Add(rowLabel);
            grid.Children.Add(rowValue);

            bool dual = el is "net" or "disk";
            Color cA = el switch
            {
                "net" => ElementColor("net", _p.NetDown),
                "disk" => ElementColor("disk", _p.NetDown),
                "cpu" => ElementColor("cpu", _p.Cpu),
                "gpu" => ElementColor("gpu", _p.Gpu),
                _ => ElementColor("ram", _p.Ram),
            };
            Color? cB = el switch
            {
                "net" => ElementColor("net", _p.NetUp),
                "disk" => ElementColor("disk", _p.Watt),
                _ => null,
            };
            Sparkline graph = CreateGraph($"rows.{el}.main",
                Math.Max(8, (30 * _rs) - 4) * _c.GraphHeightScale, dual ? 0 : 100, cA, cB);
            graph.VerticalAlignment = VerticalAlignment.Center;
            graph.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(graph, 2);
            grid.Children.Add(graph);

            string captured = el;
            _binders.Add((s, push) =>
            {
                Readout r = ReadoutFor(captured, s);
                WidgetUi.SetText(rowValue, RowText(captured, r));
                MetricLine first = r.Lines[0];
                graph.StrokeA = ColorUtil.Brush(first.Color);
                if (dual && r.Lines.Length > 1)
                {
                    MetricLine second = r.Lines[1];
                    graph.StrokeB = ColorUtil.Brush(second.Color);
                    if (push) graph.Push(s.CapturedUtc, first.Value, second.Value);
                }
                else if (push)
                {
                    graph.Push(s.CapturedUtc, first.Value);
                }
            });
            stack.Children.Add(grid);
        }
        return stack;
    }

    // ------------------------------------------------------------------ layout cards

    private static int CardRowCount(WidgetConfig c, string element) => element switch
    {
        "net" => c.ShowSecondary ? 3 : 2,
        "cpu" => c.ShowSecondary ? 2 : 1,
        "gpu" => c.ShowSecondary ? 3 : 2,
        "ram" => c.ShowSecondary ? 2 : 1,
        _ => 2,
    };

    private static bool CardRowHasGraph(string element, int index) => element switch
    {
        "net" => index < 2,
        "cpu" => index < 2,
        "gpu" => index < 3,
        "ram" => index == 0,
        "disk" => index < 2,
        _ => false,
    };

    private static bool CardRowAutoScale(string element, int index) => element switch
    {
        "net" or "disk" => true,
        "cpu" => index == 1,
        "gpu" => index == 2,
        _ => false,
    };

    private StackPanel BuildCards()
    {
        var stack = new StackPanel();
        foreach (string el in _c.Elements)
        {
            if (el == "ai")
            {
                StackPanel aiInner = new();
                TextBlock aiTitle = Txt(Loc.T("AI"), 17 * _ts, _p.TextDim, bold: true, align: TextAlignment.Right);
                aiTitle.Margin = new Thickness(0, 0, 2, 2);
                aiInner.Children.Add(aiTitle);
                aiInner.Children.Add(BuildAiBlock(false));
                Border aiCard = Surface(10, _p.Card, new Thickness(12 * _fit, 8 * _fit, 12 * _fit, 10 * _fit),
                    new Thickness(0, 0, 0, 6 * _fit));
                aiCard.Child = aiInner;
                stack.Children.Add(aiCard);
                continue;
            }
            if (el == "ds")
            {
                stack.Children.Add(BuildDsCompactCard());
                continue;
            }

            var inner = new StackPanel();
            TextBlock title = Txt(Loc.T(WidgetUi.ElementName(el)), 17 * _ts, _p.TextDim, bold: true, align: TextAlignment.Right);
            title.Margin = new Thickness(0, 0, 2, 2);
            inner.Children.Add(title);

            int count = CardRowCount(_c, el);
            var rows = new Grid[count];
            var values = new TextBlock[count];
            var graphs = new Sparkline?[count];
            for (int i = 0; i < count; i++)
            {
                var row = new Grid { MinHeight = 34 * _rs };
                TextBlock val = Txt("—", 20 * _ts, _p.Text, mono: true);
                val.VerticalAlignment = VerticalAlignment.Center;
                val.MinWidth = 96 * _ts;
                Sparkline? graph = null;
                bool hasGraph = CardRowHasGraph(el, i);
                if (hasGraph)
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.05, _c.GraphWidthScale), GridUnitType.Star) });
                    row.Children.Add(val);
                }
                else
                {
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.Children.Add(val);
                }
                if (hasGraph)
                {
                    Color initial = ElementColor(el, _p.Text);
                    graph = CreateGraph($"cards.{el}.{i}", 26 * _rs * _c.GraphHeightScale,
                        CardRowAutoScale(el, i) ? 0 : 100, initial);
                    graph.VerticalAlignment = VerticalAlignment.Center;
                    graph.Margin = new Thickness(10, 0, 0, 0);
                    Grid.SetColumn(graph, 1);
                    row.Children.Add(graph);
                }
                inner.Children.Add(row);
                rows[i] = row;
                values[i] = val;
                graphs[i] = graph;
            }
            Border card = Surface(10, _p.Card, new Thickness(12 * _fit, 8 * _fit, 12 * _fit, 10 * _fit),
                new Thickness(0, 0, 0, 6 * _fit));
            card.Child = inner;
            stack.Children.Add(card);

            string captured = el;
            _binders.Add((s, push) =>
            {
                Readout r = ReadoutFor(captured, s);
                for (int i = 0; i < rows.Length; i++)
                {
                    if (i >= r.Lines.Length)
                    {
                        WidgetUi.SetVisible(rows[i], false);
                        continue;
                    }
                    MetricLine line = r.Lines[i];
                    bool visible = i == 0 || !string.IsNullOrWhiteSpace(line.Text);
                    WidgetUi.SetVisible(rows[i], visible);
                    WidgetUi.SetText(values[i], line.Text.Length > 0 ? line.Text : "—");
                    Sparkline? g = graphs[i];
                    if (g != null)
                    {
                        g.StrokeA = ColorUtil.Brush(line.Color);
                        if (push) g.Push(s.CapturedUtc, line.Value);
                    }
                }
            });
        }
        return stack;
    }

    private Border BuildDsCompactCard()
    {
        var inner = new StackPanel();
        TextBlock title = Txt(Loc.T("DEEPSEEK"), 17 * _ts, _p.TextDim, bold: true, align: TextAlignment.Right);
        title.Margin = new Thickness(0, 0, 2, 2);
        inner.Children.Add(title);
        var vals = new TextBlock[2];
        string[] labels = { Loc.T("Saldo"), Loc.T("Speso") };
        Color[] colors = { DsAccentTextColor, DsHitTextColor };
        for (int i = 0; i < 2; i++)
        {
            var row = new Grid { MinHeight = 34 * _rs };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            TextBlock lab = Txt(labels[i], 10.5 * _ts, _p.TextDim, bold: true);
            lab.VerticalAlignment = VerticalAlignment.Center;
            TextBlock val = Txt("—", 17 * _ts, colors[i], bold: true, mono: true, align: TextAlignment.Right);
            val.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(val, 1);
            row.Children.Add(lab);
            row.Children.Add(val);
            inner.Children.Add(row);
            vals[i] = val;
        }
        _binders.Add((s, _) =>
        {
            WidgetUi.SetText(vals[0], DsSaldo(s));
            WidgetUi.SetText(vals[1], DsSpeso(s));
        });
        Border card = Surface(10, _p.Card, new Thickness(12 * _fit, 8 * _fit, 12 * _fit, 10 * _fit),
            new Thickness(0, 0, 0, 6 * _fit));
        card.Child = inner;
        return card;
    }

    // ------------------------------------------------------------------ layout tiles

    private StackPanel BuildTiles()
    {
        var root = new StackPanel();
        int metricCount = 0;
        foreach (string el in _c.Elements) if (el is not ("ai" or "ds")) metricCount++;
        UniformGrid? grid = null;
        foreach (string el in _c.Elements)
        {
            if (el == "ai")
            {
                if (grid != null) { root.Children.Add(grid); grid = null; }
                StackPanel inner = new();
                TextBlock aiTitle = Txt(Loc.T("AI"), 17 * _ts, _p.TextDim, bold: true, align: TextAlignment.Right);
                aiTitle.Margin = new Thickness(0, 0, 2, 2);
                inner.Children.Add(aiTitle);
                inner.Children.Add(BuildAiBlock(false));
                Border aiCard = Surface(10, _p.Card, new Thickness(12 * _fit, 8 * _fit, 12 * _fit, 10 * _fit),
                    new Thickness(4 * _fit));
                aiCard.Child = inner;
                root.Children.Add(aiCard);
                continue;
            }
            if (el == "ds")
            {
                if (grid != null) { root.Children.Add(grid); grid = null; }
                root.Children.Add(BuildDsCompactCard());
                continue;
            }
            if (grid == null)
                grid = new UniformGrid { Columns = metricCount == 1 ? 1 : 2, Margin = new Thickness(-4) };
            grid.Children.Add(BuildTile(el));
        }
        if (grid != null) root.Children.Add(grid);
        return root;
    }

    private Border BuildTile(string el)
    {
        Color dim = _p.TextDim;
        Color text = _p.Text;

        TextBlock icon = Fx.Icon(ElGlyph(el), 15 * _ts, ColorUtil.Brush(dim));
        TextBlock name = Txt(Loc.T(WidgetUi.ElementName(el)), 10 * _ts, dim, bold: true);
        TextBlock main = Txt("—", 26 * _ts, text, bold: true, mono: true);
        TextBlock sub = Txt("", 10 * _ts, dim);
        var inner = new StackPanel();
        inner.Children.Add(icon);
        inner.Children.Add(name);
        inner.Children.Add(main);

        Grid? trackGrid = null;
        Border? fill = null;
        FillBar? fillBar = null;
        if (el != "disk")
        {
            var track = new Border
            {
                Height = 3 * _fit,
                CornerRadius = new CornerRadius(2),
                Background = ColorUtil.Brush(_p.Track),
                Margin = new Thickness(0, 5 * _fit, 0, 5 * _fit),
            };
            fill = new Border
            {
                Height = 3 * _fit,
                CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Background = ColorUtil.Brush(_p.Cpu),
                Width = 0,
            };
            trackGrid = new Grid();
            trackGrid.Children.Add(track);
            trackGrid.Children.Add(fill);
            fillBar = new FillBar(trackGrid, fill, 90);
            inner.Children.Add(trackGrid);
        }

        bool dual = el is "net" or "disk";
        Color cA = el switch
        {
            "net" => ElementColor("net", _p.NetDown),
            "disk" => ElementColor("disk", _p.NetDown),
            "cpu" => ElementColor("cpu", _p.Cpu),
            "gpu" => ElementColor("gpu", _p.Gpu),
            _ => ElementColor("ram", _p.Ram),
        };
        Color? cB = el switch
        {
            "net" => ElementColor("net", _p.NetUp),
            "disk" => ElementColor("disk", _p.Watt),
            _ => null,
        };
        Sparkline graph = CreateGraph($"tiles.{el}.main", 18 * _ts * _c.GraphHeightScale, dual ? 0 : 100, cA, cB);
        graph.Margin = new Thickness(0, 2 * _fit, 0, 0);
        inner.Children.Add(graph);
        sub.Margin = new Thickness(0, 1 * _fit, 0, 0);
        inner.Children.Add(sub);

        Border tile = Surface(10, _p.Card, new Thickness(10 * _fit, 8 * _fit, 10 * _fit, 10 * _fit),
            new Thickness(4 * _fit));
        tile.Child = inner;

        string captured = el;
        _binders.Add((s, push) =>
        {
            Readout r = ReadoutFor(captured, s);
            bool ramTile = captured == "ram";
            WidgetUi.SetText(main, ramTile ? Formats.Percent(r.Bar * 100, 0) : r.Main);
            WidgetUi.SetText(sub, ramTile
                ? r.Main + (_c.ShowSecondary && r.Sub.Length > 0 ? " · " + r.Sub : "")
                : r.Sub);
            if (trackGrid != null && fill != null && fillBar != null)
            {
                WidgetUi.SetVisible(trackGrid, r.HasBar);
                MetricLine first = r.Lines[0];
                var brush = ColorUtil.Brush(first.Color);
                WidgetUi.SetBrush(fill, Border.BackgroundProperty, brush);
                fillBar.SetFraction(r.Bar);
            }
            MetricLine primary = r.Lines[0];
            graph.StrokeA = ColorUtil.Brush(primary.Color);
            if (dual && r.Lines.Length > 1)
            {
                MetricLine second = r.Lines[1];
                graph.StrokeB = ColorUtil.Brush(second.Color);
                if (push) graph.Push(s.CapturedUtc, primary.Value, second.Value);
            }
            else if (push)
            {
                graph.Push(s.CapturedUtc, primary.Value);
            }
        });
        return tile;
    }

    // ------------------------------------------------------------------ layout panel

    private StackPanel BuildPanel(bool graphs)
    {
        var root = new StackPanel();
        if (_c.ShowTitle)
        {
            var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2 * _u, 0, 0, 5 * _u) };
            title.Children.Add(Fx.Icon("\uE945", 13 * _u, ColorUtil.Brush(_p.Text), new Thickness(0, 0, 6 * _u, 0)));
            title.Children.Add(Txt("HW Widget", 13 * _u, _p.Text, bold: true));
            root.Children.Add(title);
        }
        foreach (string el in _c.Elements)
            root.Children.Add(BuildPanelSection(el, graphs));
        return root;
    }

    private StackPanel BuildPanelSection(string el, bool graphs)
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 10 * _u * _rs) };
        var headerContent = new StackPanel { Orientation = Orientation.Horizontal };
        headerContent.Children.Add(Fx.Icon(ElGlyph(el), 11.5 * _u, ColorUtil.Brush(_p.TextDim), new Thickness(0, 0, 5 * _u, 0)));
        headerContent.Children.Add(Txt(Loc.T(WidgetUi.ElementName(el)), 11.5 * _u, _p.Text, bold: true));

        if (el is "cpu" or "gpu" or "ram" or "disk" or "net")
        {
            var detail = new DetailPopup(_p, _u, el, DetailKindOf(el));
            detail.OpenRequested += OnDetailOpenRequested;
            detail.Closed += OnDetailClosed;
            _details.Add(detail);
            headerContent.Children.Add(detail.Trigger);
        }
        headerContent.VerticalAlignment = VerticalAlignment.Center;

        var header = new Grid { Margin = new Thickness(2 * _u, 0, 0, 3 * _u * _rs) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(headerContent, 0);
        header.Children.Add(headerContent);
        if (el == "ds")
        {
            Button refresh = WidgetUi.IconButton(_p, "\uE72C", 10 * _u, 5 * _u, 5 * _u, 1.5 * _u,
                "Aggiorna saldo, token e API", "Aggiorna saldo, token e API");
            refresh.Click += (_, _) => OnRefreshClick(refresh);
            Grid.SetColumn(refresh, 2);
            header.Children.Add(refresh);
        }
        section.Children.Add(header);

        var body = new StackPanel();
        switch (el)
        {
            case "cpu":
                body.Children.Add(BuildMetricRow("cpu.use", "cpu", Loc.T("Uso"),
                    s => Formats.Percent(s.Cpu.UsagePercent, 1), s => s.Cpu.UsagePercent, s => s.Cpu.UsagePercent,
                    graphs, false, true));
                break;
            case "gpu":
            {
                var rows = new List<FrameworkElement>();
                rows.Add(BuildMetricRow("gpu.use", "gpu", Loc.T("Uso"),
                    s => s.Gpu.Available ? Formats.Percent(s.Gpu.UsagePercent, 1) : EmptyValue,
                    s => s.Gpu.Available ? s.Gpu.UsagePercent : 0,
                    s => s.Gpu.Available ? s.Gpu.UsagePercent : 0,
                    graphs, false, false));
                if (_c.ShowSecondary)
                {
                    rows.Add(BuildMetricRow("gpu.temp", "gpu", Loc.T("Temp"),
                        s => s.Gpu.Available ? Formats.Temperature(s.Gpu.TemperatureC) : EmptyValue,
                        s => s.Gpu.Available ? s.Gpu.TemperatureC : 0,
                        s => s.Gpu.Available ? s.Gpu.TemperatureC : 0,
                        graphs, true, false));
                }
                rows.Add(BuildMetricRow("gpu.vram", "gpu", "VRAM",
                    s => s.Gpu.Available && s.Gpu.VramTotalGb > 0
                        ? Formats.Memory(s.Gpu.VramUsedGb, s.Gpu.VramTotalGb)
                        : EmptyValue,
                    s => s.Gpu.Available && s.Gpu.VramTotalGb > 0 ? s.Gpu.VramUsedGb * 100 / s.Gpu.VramTotalGb : 0,
                    s => s.Gpu.Available && s.Gpu.VramTotalGb > 0 ? s.Gpu.VramUsedGb * 100 / s.Gpu.VramTotalGb : 0,
                    graphs, false, true));
                foreach (FrameworkElement row in rows) body.Children.Add(row);
                break;
            }
            case "ram":
                body.Children.Add(BuildMetricRow("ram.use", "ram", Loc.T("Uso"),
                    s => Formats.Memory(s.Ram.UsedGb, s.Ram.TotalGb), s => s.Ram.UsagePercent,
                    s => s.Ram.UsagePercent, graphs, false, true));
                break;
            case "disk":
                body.Children.Add(BuildPairRow("disk", graphs,
                    (Loc.T("Lettura"), s => Formats.Rate(s.Disk.ReadBytesPerSecond), s => s.Disk.ReadBytesPerSecond, _p.NetDown),
                    (Loc.T("Scrittura"), s => Formats.Rate(s.Disk.WriteBytesPerSecond), s => s.Disk.WriteBytesPerSecond, _p.Watt)));
                break;
            case "net":
                body.Children.Add(BuildPairRow("net", graphs,
                    (Loc.T("Upload"), s => Formats.Rate(s.Network.UpBytesPerSecond), s => s.Network.UpBytesPerSecond, _p.NetUp),
                    (Loc.T("Download"), s => Formats.Rate(s.Network.DownBytesPerSecond), s => s.Network.DownBytesPerSecond, _p.NetDown)));
                break;
            case "ai":
                body.Children.Add(BuildAiBlock(true));
                break;
            case "ds":
                body.Children.Add(BuildDeepSeekPanel());
                section.Children.Add(body);
                return section;
        }

        Border card = Surface(9 * _u, _p.Card, new Thickness(CardPad, 9 * _u * _rs, CardPad, CardBottom), new Thickness(0));
        card.Child = body;
        section.Children.Add(card);
        return section;
    }

    private StackPanel BuildMetricRow(string key, string element, string label,
        Func<SensorSnapshot, string> text, Func<SensorSnapshot, double> percent,
        Func<SensorSnapshot, double> graphValue, bool graphs, bool isTemp, bool isLast)
    {
        var inner = new StackPanel { Margin = new Thickness(0, 0, 0, isLast ? 0 : RowGap) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock lab = Fx.Text(label, 10 * _u, ColorUtil.Brush(_p.TextDim));
        lab.VerticalAlignment = VerticalAlignment.Center;
        TextBlock val = Fx.Mono("—", 12 * _u, ColorUtil.Brush(_p.Text), FontWeights.SemiBold, TextAlignment.Right);
        val.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(val, 1);
        top.Children.Add(lab);
        top.Children.Add(val);
        inner.Children.Add(top);

        double trackHeight = 8.5 * _u * _rs;
        var track = new Border
        {
            Height = trackHeight,
            CornerRadius = new CornerRadius(trackHeight / 2),
            Background = ColorUtil.Brush(_p.Track),
        };
        var fill = new Border
        {
            Height = trackHeight,
            CornerRadius = new CornerRadius(trackHeight / 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = ColorUtil.Brush(_p.Ok),
            Width = 0,
        };
        var bar = new Grid { Margin = new Thickness(0, 5 * _u * _rs, 0, 0) };
        bar.Children.Add(track);
        bar.Children.Add(fill);
        inner.Children.Add(bar);
        var fillBar = new FillBar(bar, fill, 140);

        Sparkline? graph = null;
        if (graphs)
        {
            graph = CreateGraph($"panel.{key}", 24 * _u * _c.GraphHeightScale, isTemp ? 0 : 100, _p.Ok);
            graph.Margin = new Thickness(-CardPad, 6 * _u * _rs, -CardPad, isLast ? GraphClearance : 0);
            inner.Children.Add(graph);
        }

        _binders.Add((s, push) =>
        {
            WidgetUi.SetText(val, text(s));
            double p = double.IsFinite(percent(s)) ? Math.Clamp(percent(s), 0, 100) : 0;
            Color tone = MeterColor(element, p, isTemp);
            var brush = ColorUtil.Brush(tone);
            WidgetUi.SetBrush(val, TextBlock.ForegroundProperty, brush);
            WidgetUi.SetBrush(fill, Border.BackgroundProperty, brush);
            fillBar.SetFraction(p / 100.0);
            if (graph != null)
            {
                graph.StrokeA = brush;
                if (push) graph.Push(s.CapturedUtc, graphValue(s));
            }
        });
        return inner;
    }

    private Grid BuildPairRow(string element, bool graphs,
        (string Label, Func<SensorSnapshot, string> Text, Func<SensorSnapshot, double> Value, Color Fallback) left,
        (string Label, Func<SensorSnapshot, string> Text, Func<SensorSnapshot, double> Value, Color Fallback) right)
    {
        var grid = new Grid { Margin = new Thickness(0, 3 * _u * (_rs - 1), 0, 3 * _u * (_rs - 1)) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Color colorLeft = ElementColor(element, left.Fallback);
        Color colorRight = ElementColor(element, right.Fallback);
        TextBlock valLeft = Fx.Mono("—", 12.5 * _u, ColorUtil.Brush(colorLeft), FontWeights.SemiBold, TextAlignment.Center);
        TextBlock valRight = Fx.Mono("—", 12.5 * _u, ColorUtil.Brush(colorRight), FontWeights.SemiBold, TextAlignment.Center);
        var cellLeft = new StackPanel();
        cellLeft.Children.Add(Fx.Text(left.Label, 10 * _u, ColorUtil.Brush(_p.TextDim), align: TextAlignment.Center));
        cellLeft.Children.Add(valLeft);
        var cellRight = new StackPanel { Margin = new Thickness(8 * _u, 0, 0, 0) };
        cellRight.Children.Add(Fx.Text(right.Label, 10 * _u, ColorUtil.Brush(_p.TextDim), align: TextAlignment.Center));
        cellRight.Children.Add(valRight);

        Sparkline? graphLeft = null, graphRight = null;
        if (graphs)
        {
            graphLeft = CreateGraph($"panel.{element}.l", 22 * _u * _c.GraphHeightScale, 0, colorLeft);
            graphLeft.Margin = new Thickness(-CardPad, 5 * _u * _rs, 0, GraphClearance);
            cellLeft.Children.Add(graphLeft);
            graphRight = CreateGraph($"panel.{element}.r", 22 * _u * _c.GraphHeightScale, 0, colorRight);
            graphRight.Margin = new Thickness(0, 5 * _u * _rs, -CardPad, GraphClearance);
            cellRight.Children.Add(graphRight);
        }
        Grid.SetColumn(cellLeft, 0);
        Grid.SetColumn(cellRight, 1);
        grid.Children.Add(cellLeft);
        grid.Children.Add(cellRight);

        _binders.Add((s, push) =>
        {
            WidgetUi.SetText(valLeft, left.Text(s));
            WidgetUi.SetText(valRight, right.Text(s));
            if (push)
            {
                graphLeft?.Push(s.CapturedUtc, left.Value(s));
                graphRight?.Push(s.CapturedUtc, right.Value(s));
            }
        });
        return grid;
    }

    // ------------------------------------------------------------------ sezione AI

    private (string Name, Color Tone) ProviderInfo(string provider) => provider switch
    {
        "openai" => ("ChatGPT", _p.NetDown),
        "anthropic" => ("Claude", _p.Watt),
        _ => ("DeepSeek", _p.Ok),
    };

    private StackPanel BuildAiBlock(bool panelScale)
    {
        var block = new StackPanel();
        double s = panelScale ? _u : _ts;
        double v = (panelScale ? _u : 1.0) * _rs;
        if (_c.AiProviders.Count == 0)
        {
            TextBlock none = Txt(Loc.T("Nessun fornitore attivo"), 10.5 * s, _p.TextDim);
            none.Margin = new Thickness(0, 2 * v, 0, 2 * v);
            block.Children.Add(none);
            return block;
        }
        bool firstProvider = true;
        foreach (string provider in _c.AiProviders)
        {
            string key = provider;
            (string providerName, Color tone) = ProviderInfo(key);
            TextBlock header = Fx.Text(providerName, 11.5 * s, ColorUtil.Brush(tone), FontWeights.SemiBold);
            header.Margin = new Thickness(0, firstProvider ? 0 : 9 * v, 0, 4 * v);
            block.Children.Add(header);
            firstProvider = false;
            (FrameworkElement remainRow, TextBlock remainVal) = BuildAiValueRow(Loc.T("Rimasto"), s, v, tone, false);
            (FrameworkElement spentRow, TextBlock spentVal) = BuildAiValueRow(Loc.T("Consumato"), s, v, tone, false);
            (FrameworkElement tokenRow, TextBlock tokenVal) = BuildAiValueRow(Loc.T("Token totali"), s, v, tone, true);
            block.Children.Add(remainRow);
            block.Children.Add(spentRow);
            block.Children.Add(tokenRow);
            _binders.Add((snap, _) =>
            {
                WidgetUi.SetText(remainVal, AiRemaining(key, snap));
                WidgetUi.SetText(spentVal, AiSpent(key, snap));
                WidgetUi.SetText(tokenVal, AiTokens(key, snap));
            });
        }
        return block;
    }

    private (FrameworkElement Row, TextBlock Value) BuildAiValueRow(string label, double s, double v, Color tone, bool last)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, last ? 0 : 6 * v) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock lab = Fx.Text(label, 10.5 * s, ColorUtil.Brush(_p.TextDim));
        lab.VerticalAlignment = VerticalAlignment.Center;
        TextBlock val = Fx.Mono("—", 12 * s, ColorUtil.Brush(tone), FontWeights.SemiBold, TextAlignment.Right);
        val.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(val, 1);
        grid.Children.Add(lab);
        grid.Children.Add(val);
        return (grid, val);
    }

    private string AiRemaining(string provider, SensorSnapshot s)
    {
        switch (provider)
        {
            case "deepseek":
                return FirstNonEmpty(s.Ai.DeepSeekBalance, s.Ai.Deep.Balance);
            case "openai":
                return BudgetRemaining("openai", s.Ai.OpenAiMonth, s.Ai.OpenAiMonthValue);
            case "anthropic":
                return BudgetRemaining("anthropic", s.Ai.AnthropicMonth, s.Ai.AnthropicMonthValue);
            default:
                return EmptyValue;
        }
    }

    private string BudgetRemaining(string provider, string monthText, double spent)
    {
        double budget = _c.AiBudget(provider);
        if (budget <= 0 || string.IsNullOrWhiteSpace(monthText) || !double.IsFinite(spent)) return EmptyValue;
        return Formats.Money(Math.Max(0, budget - spent));
    }

    private string AiSpent(string provider, SensorSnapshot s) => provider switch
    {
        "deepseek" => FirstNonEmpty(s.Ai.DeepSeekSpent, s.Ai.Deep.Spent),
        "openai" => NonEmptyOrNd(s.Ai.OpenAiMonth),
        "anthropic" => NonEmptyOrNd(s.Ai.AnthropicMonth),
        _ => EmptyValue,
    };

    private string AiTokens(string provider, SensorSnapshot s) => provider switch
    {
        "openai" => NonEmptyOrNd(s.Ai.CodexTokens),
        "anthropic" => NonEmptyOrNd(s.Ai.ClaudeTokens),
        _ => EmptyValue,
    };

    private static string DsSaldo(SensorSnapshot s)
    {
        if (!string.IsNullOrWhiteSpace(s.Ai.DeepSeekBalance)) return s.Ai.DeepSeekBalance;
        if (!string.IsNullOrWhiteSpace(s.Ai.Deep.Balance)) return s.Ai.Deep.Balance;
        return EmptyValue;
    }

    private static string DsSpeso(SensorSnapshot s)
    {
        if (!string.IsNullOrWhiteSpace(s.Ai.DeepSeekSpent)) return s.Ai.DeepSeekSpent;
        if (!string.IsNullOrWhiteSpace(s.Ai.Deep.Spent)) return s.Ai.Deep.Spent;
        return EmptyValue;
    }

    // ------------------------------------------------------------------ DeepSeek completo

    private sealed class DsModelSlot
    {
        public Border Box = null!;
        public TextBlock Name = null!, Cost = null!, Tokens = null!, Hit = null!;
        public FillBar Fill = null!;
    }

    private StackPanel BuildDeepSeekPanel()
    {
        var block = new StackPanel();

        // ---- saldo ----
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        TextBlock icon = Fx.Icon(DsGlyph.Money, 10 * _u, ColorUtil.Brush(_p.TextDim), new Thickness(0, 0, 5 * _u, 0));
        head.Children.Add(icon);
        TextBlock label = Fx.Text(Loc.T("Saldo"), 9 * _u, ColorUtil.Brush(_p.TextDim));
        label.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(label, 1);
        head.Children.Add(label);
        TextBlock chipText = Fx.Text("—", 8.5 * _u, ColorUtil.Brush(DsHitTextColor), FontWeights.SemiBold);
        Border chip = new()
        {
            CornerRadius = new CornerRadius(7 * _u),
            Padding = new Thickness(7 * _u, 1.5 * _u, 7 * _u, 1.5 * _u),
            Background = WidgetUi.Tint(DsHit, 0x2E),
            Child = chipText,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(chip, 2);
        head.Children.Add(chip);
        TextBlock amount = Fx.Text("—", 16 * _u, ColorUtil.Brush(DsAccentTextColor), FontWeights.SemiBold);
        amount.Margin = new Thickness(0, 3 * _u, 0, 6 * _u);

        var pair = new Grid();
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pair.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        (Border todayBox, TextBlock todayVal) = BuildDsStat(DsGlyph.Sun, Loc.T("Oggi"));
        (Border monthBox, TextBlock monthVal) = BuildDsStat(DsGlyph.Calendar, Loc.T("Mese"));
        monthBox.Margin = new Thickness(5 * _u, 0, 0, 0);
        Grid.SetColumn(todayBox, 0);
        Grid.SetColumn(monthBox, 1);
        pair.Children.Add(todayBox);
        pair.Children.Add(monthBox);

        var balanceBody = new StackPanel();
        balanceBody.Children.Add(head);
        balanceBody.Children.Add(amount);
        balanceBody.Children.Add(pair);
        Border balanceCard = Surface(8 * _u, WidgetUi.OverlayColor(_p, 0x14),
            new Thickness(9 * _u, 7 * _u, 9 * _u, 7 * _u), new Thickness(0, 0, 0, 6 * _u * _rs));
        balanceCard.Child = balanceBody;
        block.Children.Add(balanceCard);

        _binders.Add((s, _) =>
        {
            DeepSeekUsage d = s.Ai.Deep;
            bool hasDeep = !string.IsNullOrWhiteSpace(d.Balance);
            bool hasSummary = !string.IsNullOrWhiteSpace(s.Ai.DeepSeekBalance);
            bool hasBalance = hasDeep || hasSummary;
            double value = hasDeep ? d.BalanceValue : s.Ai.DeepSeekValue;
            string amountText = hasDeep
                ? Formats.CurrencyMoney(value, d.Currency)
                : hasSummary ? s.Ai.DeepSeekBalance : EmptyValue;
            WidgetUi.SetText(amount, amountText);
            bool available = d.Available || (!hasDeep && hasSummary);
            Color tone = available ? DsHit : _p.Warn;
            Color toneText = available ? DsHitTextColor : _p.Warn;
            WidgetUi.SetVisible(chip, hasBalance);
            WidgetUi.SetBrush(chip, Border.BackgroundProperty, WidgetUi.Tint(tone, 0x2E));
            WidgetUi.SetBrush(chipText, TextBlock.ForegroundProperty, ColorUtil.Brush(toneText));
            WidgetUi.SetText(chipText, Loc.T(available ? "disponibile" : "non disponibile"));
            WidgetUi.SetText(todayVal, NonEmptyOrNd(d.TodayCost));
            WidgetUi.SetText(monthVal, NonEmptyOrNd(d.MonthCost));
        });

        // ---- modelli ----
        for (int i = 0; i < DsMaxModels; i++)
            block.Children.Add(BuildDsModelRow(i, out DsModelSlot slot));
        _binders.Add((s, _) =>
        {
            DeepSeekUsage d = s.Ai.Deep;
            double total = 0;
            for (int i = 0; i < d.Models.Count; i++) total += d.Models[i].Tokens;
            for (int i = 0; i < _dsSlots.Count; i++)
            {
                DsModelSlot slot = _dsSlots[i];
                if (i >= d.Models.Count)
                {
                    WidgetUi.SetVisible(slot.Box, false);
                    continue;
                }
                DeepSeekModel model = d.Models[i];
                WidgetUi.SetVisible(slot.Box, true);
                WidgetUi.SetText(slot.Name, model.Name);
                WidgetUi.SetText(slot.Cost, Formats.CurrencyMoney(model.Cost, d.Currency));
                WidgetUi.SetText(slot.Tokens, Formats.CompactTokens(model.Tokens) + " token");
                WidgetUi.SetText(slot.Hit, $"{model.HitPct:0}% cache hit");
                double share = total > 0 ? model.Tokens / total : 0;
                slot.Fill.SetFraction(share, 2);
            }
        });

        // ---- andamento giornaliero ----
        var chartHead = new Grid { Margin = new Thickness(0, 0, 0, 4 * _u) };
        chartHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chartHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chartHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        chartHead.Children.Add(Fx.Icon(DsGlyph.Trend, 10 * _u, ColorUtil.Brush(_p.TextDim), new Thickness(0, 0, 5 * _u, 0)));
        TextBlock chartTitle = Fx.Text(Loc.T("Consumo"), 9 * _u, ColorUtil.Brush(_p.TextDim));
        chartTitle.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(chartTitle, 1);
        chartHead.Children.Add(chartTitle);
        TextBlock chartTotal = Fx.Text("", 9 * _u, ColorUtil.Brush(_p.TextDim), align: TextAlignment.Right);
        chartTotal.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(chartTotal, 2);
        chartHead.Children.Add(chartTotal);
        DeepSeekDailyChart chart = new(_series, _p, _u, _c.GraphHeightScale, _extraGraphHeight, DsAccentColor);
        _graphs++;
        var chartBody = new StackPanel();
        chartBody.Children.Add(chartHead);
        chartBody.Children.Add(chart);
        Border chartCard = Surface(8 * _u, WidgetUi.OverlayColor(_p, 0x14),
            new Thickness(9 * _u, 7 * _u, 9 * _u, 7 * _u), new Thickness(0, 0, 0, 6 * _u * _rs));
        chartCard.Child = chartBody;
        chartCard.Visibility = Visibility.Collapsed;
        block.Children.Add(chartCard);
        _binders.Add((s, _) =>
        {
            List<DeepSeekDay> days = s.Ai.Deep.Days;
            bool hasDays = days.Count > 0;
            WidgetUi.SetVisible(chartCard, hasDays);
            if (hasDays)
            {
                double total = 0;
                int from = days.Count > 7 ? days.Count - 7 : 0;
                for (int i = from; i < days.Count; i++) total += days[i].Tokens;
                WidgetUi.SetText(chartTotal, Loc.T("Totale") + " " + Formats.CompactTokens(total));
            }
            else
            {
                WidgetUi.SetText(chartTotal, "");
            }
            chart.Update(days);
        });

        TextBlock hint = Fx.Text("", 9 * _u, ColorUtil.Brush(_p.TextDim), align: TextAlignment.Center);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.HorizontalAlignment = HorizontalAlignment.Stretch;
        hint.Margin = new Thickness(0, 2 * _u, 0, 0);
        hint.Visibility = Visibility.Collapsed;
        block.Children.Add(hint);
        _binders.Add((s, _) =>
        {
            bool show = !s.Ai.Deep.HasUsage;
            WidgetUi.SetText(hint, show ? Loc.T(DsHint) : "");
            WidgetUi.SetVisible(hint, show);
        });
        return block;
    }

    private Border BuildDsModelRow(int index, out DsModelSlot slot)
    {
        Color fillTone = index switch { 0 => DsAccent, 1 => DsOut, _ => DsHit };
        Color textTone = index switch { 0 => DsAccentTextColor, 1 => DsOutTextColor, _ => DsHitTextColor };
        var badge = new Border
        {
            Width = 19 * _u,
            Height = 19 * _u,
            CornerRadius = new CornerRadius(9.5 * _u),
            Background = WidgetUi.Tint(fillTone, 0x2E),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Fx.Icon(DsGlyph.Model, 9 * _u, ColorUtil.Brush(textTone)),
            Margin = new Thickness(0, 0, 7 * _u, 0),
        };
        TextBlock name = Txt("—", 10.5 * _u, _p.Text, bold: true);
        TextBlock cost = Txt("—", 10.5 * _u, _p.Text, bold: true, align: TextAlignment.Right);
        TextBlock tokens = Txt("—", 8.5 * _u, _p.TextDim);
        TextBlock hit = Txt("—", 8.5 * _u, textTone, align: TextAlignment.Right);
        var track = new Border
        {
            Height = 3.5 * _u,
            CornerRadius = new CornerRadius(2 * _u),
            Background = ColorUtil.Brush(_p.Track),
        };
        var fill = new Border
        {
            Height = 3.5 * _u,
            CornerRadius = new CornerRadius(2 * _u),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = ColorUtil.Brush(fillTone),
            Width = 0,
        };
        var bar = new Grid { Margin = new Thickness(0, 4 * _u, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(track);
        bar.Children.Add(fill);
        var fillBar = new FillBar(bar, fill, 90);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRowSpan(badge, 2);
        Grid.SetColumn(badge, 0);
        grid.Children.Add(badge);
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        Grid.SetColumn(cost, 2);
        grid.Children.Add(cost);
        tokens.Margin = new Thickness(0, 1 * _u, 0, 0);
        Grid.SetRow(tokens, 1);
        Grid.SetColumn(tokens, 1);
        grid.Children.Add(tokens);
        hit.Margin = new Thickness(6 * _u, 1 * _u, 0, 0);
        Grid.SetRow(hit, 1);
        Grid.SetColumn(hit, 2);
        grid.Children.Add(hit);
        Grid.SetRow(bar, 2);
        Grid.SetColumn(bar, 1);
        Grid.SetColumnSpan(bar, 2);
        grid.Children.Add(bar);

        Border box = Surface(8 * _u, WidgetUi.OverlayColor(_p, 0x14),
            new Thickness(9 * _u, 7 * _u, 9 * _u, 7 * _u), new Thickness(0, 0, 0, 5 * _u * _rs));
        box.Child = grid;
        slot = new DsModelSlot
        {
            Box = box,
            Name = name,
            Cost = cost,
            Tokens = tokens,
            Hit = hit,
            Fill = fillBar,
        };
        _dsSlots.Add(slot);
        return box;
    }

    private (Border Box, TextBlock Value) BuildDsStat(string glyph, string label)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(Fx.Icon(glyph, 9 * _u, ColorUtil.Brush(_p.Warn), new Thickness(0, 0, 4 * _u, 0)));
        header.Children.Add(Fx.Text(label, 8.5 * _u, ColorUtil.Brush(_p.TextDim)));
        var stack = new StackPanel();
        stack.Children.Add(header);
        TextBlock value = Fx.Text("—", 11 * _u, ColorUtil.Brush(_p.Warn), FontWeights.SemiBold);
        value.Margin = new Thickness(0, 2 * _u, 0, 0);
        stack.Children.Add(value);
        Border box = Surface(6 * _u, WidgetUi.OverlayColor(_p, 0x18),
            new Thickness(7 * _u, 5 * _u, 7 * _u, 6 * _u), new Thickness(0));
        box.Child = stack;
        return (box, value);
    }
}
