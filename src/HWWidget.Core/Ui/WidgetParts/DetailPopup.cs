using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using HWWidgetNext.Models;
using HWWidgetNext.Services;

namespace HWWidgetNext.Ui.WidgetParts;

/// <summary>
/// Popup dettagli ancorato a un pulsante icona accessibile. Il contenuto viene costruito
/// una volta per struttura e poi aggiornato in place; se i dettagli non sono ancora
/// arrivati mostra "in attesa…"/"n/d". Il popup non conosce i sensori: è la vista a
/// tradurre apertura/chiusura in <c>DetailDemandChanged</c>.
/// </summary>
internal sealed class DetailPopup
{
    private readonly Palette _p;
    private readonly double _u;
    private readonly string _element;
    private readonly Popup _popup;
    private readonly StackPanel _body = new();
    private readonly List<Action<SensorSnapshot>> _updaters = new();
    private bool _built;
    private string _lastSignature = "";

    public DetailKind Kind { get; }
    public Button Trigger { get; }
    public bool IsOpen => _popup.IsOpen;

    public event Action<DetailPopup>? OpenRequested;
    public event Action<DetailPopup>? Closed;

    public DetailPopup(Palette palette, double unit, string element, DetailKind kind)
    {
        _p = palette;
        _u = Math.Max(0.85, unit);
        _element = element;
        Kind = kind;

        string elementName = Loc.T(WidgetUi.ElementName(element));
        string tip = $"{Loc.T("Dettagli")} {elementName}";
        Trigger = WidgetUi.IconButton(palette, "\uE946", 10 * _u, 5 * _u, 4 * _u, 1.5 * _u,
            tip, tip);
        Trigger.Margin = new Thickness(4 * _u, 0, 0, 0);
        Trigger.Click += (_, _) => OpenRequested?.Invoke(this);
        Trigger.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _popup!.IsOpen)
            {
                _popup.IsOpen = false;
                e.Handled = true;
            }
        };
        _popup = new Popup
        {
            PlacementTarget = Trigger,
            Placement = PlacementMode.Bottom,
            AllowsTransparency = true,
            StaysOpen = false,
            PopupAnimation = PopupAnimation.Slide,
            VerticalOffset = 6 * _u,
            HorizontalOffset = 0,
            Focusable = false,
        };
        _popup.Closed += (_, _) => Closed?.Invoke(this);
    }

    public void Open(SensorSnapshot snapshot)
    {
        EnsureShell();
        Update(snapshot);
        _popup.IsOpen = true;
    }

    public void Close()
    {
        if (_popup.IsOpen) _popup.IsOpen = false;
    }

    public void Dispose()
    {
        OpenRequested = null;
        Closed = null;
        if (_popup.IsOpen) _popup.IsOpen = false;
        _popup.Child = null;
        _updaters.Clear();
    }

    /// <summary>Costruisce scroll, card e ombra solo al primo uso: le viste probe non pagano il costo.</summary>
    private void EnsureShell()
    {
        if (_popup.Child != null) return;
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 320 * _u,
            Content = _body,
            Focusable = false,
        };
        scroll.Resources = new ResourceDictionary { [typeof(ScrollBar)] = WidgetUi.ScrollbarStyle(_p) };
        scroll.Loaded += (_, _) =>
        {
            scroll.ApplyTemplate();
            if (scroll.Template.FindName("PART_VerticalScrollBar", scroll) is ScrollBar bar)
            {
                bar.Width = 8;
                bar.Style = WidgetUi.ScrollbarStyle(_p);
            }
        };
        var inner = new Border
        {
            CornerRadius = new CornerRadius(9 * _u),
            Background = ColorUtil.Brush(_p.Card),
            Padding = new Thickness(10 * _u, 8 * _u, 10 * _u, 9 * _u),
            Child = scroll,
        };
        var card = new Border
        {
            MinWidth = 170 * _u,
            MaxWidth = 270 * _u,
            CornerRadius = new CornerRadius(10 * _u),
            Background = ColorUtil.Brush(Color.FromArgb(0xF2, _p.Panel.R, _p.Panel.G, _p.Panel.B)),
            BorderBrush = ColorUtil.Brush(_p.PanelBorder),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(1),
            Margin = new Thickness(8),
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.45,
            },
            Child = inner,
        };
        _popup.Child = card;
    }

    /// <summary>Aggiorna il contenuto (solo quando il chiamante lo ritiene aperto).</summary>
    public void Update(SensorSnapshot snapshot)
    {
        string signature = Signature(_element, snapshot);
        if (!_built || !string.Equals(signature, _lastSignature, StringComparison.Ordinal))
        {
            _lastSignature = signature;
            _built = true;
            Build(snapshot);
        }
        for (int i = 0; i < _updaters.Count; i++) _updaters[i](snapshot);
    }

    private void Build(SensorSnapshot initial)
    {
        _body.Children.Clear();
        _updaters.Clear();

        TextBlock title = Fx.Text($"{Loc.T(WidgetUi.ElementName(_element))} · {Loc.T("Dettagli")}",
            9 * _u, ColorUtil.Brush(_p.TextDim), FontWeights.SemiBold);
        title.Margin = new Thickness(0, 0, 0, 7 * _u);
        _body.Children.Add(title);

        switch (_element)
        {
            case "cpu":
                BuildCpu(initial);
                break;
            case "gpu":
                BuildGpu(initial);
                break;
            case "ram":
                BuildRam();
                break;
            case "disk":
                BuildDisk(initial);
                break;
            default:
                BuildNetwork();
                break;
        }
    }

    private void BuildCpu(SensorSnapshot initial)
    {
        Color tone = _p.Cpu;
        AddRow(Loc.T("Totale"), s => Formats.Percent(s.Cpu.UsagePercent, 0),
            s => s.Cpu.UsagePercent, _ => tone);
        int count = initial.Cpu.Cores.Count;
        if (count == 0)
        {
            AddRow(Loc.T("Core"), _ => "in attesa…");
            return;
        }
        for (int i = 0; i < count; i++)
        {
            int idx = i;
            string name = initial.Cpu.Cores[i].Name;
            AddRow(name,
                s => idx < s.Cpu.Cores.Count ? Formats.Percent(s.Cpu.Cores[idx].Percent, 0) : "n/d",
                s => idx < s.Cpu.Cores.Count ? s.Cpu.Cores[idx].Percent : 0,
                _ => tone);
        }
    }

    private void BuildGpu(SensorSnapshot initial)
    {
        Color tone = _p.Gpu;
        if (!initial.Gpu.Available)
        {
            AddRow(Loc.T("Uso"), _ => "n/d", _ => 0, _ => tone);
            AddRow("GPU", _ => "n/d");
            return;
        }
        AddRow(Loc.T("Uso"), s => s.Gpu.Available ? Formats.Percent(s.Gpu.UsagePercent, 0) : "n/d",
            s => s.Gpu.Available ? s.Gpu.UsagePercent : 0, _ => tone);
        int count = initial.Gpu.Engines.Count;
        if (count == 0)
        {
            AddRow(Loc.T("Engine"), _ => "in attesa…");
            return;
        }
        for (int i = 0; i < count; i++)
        {
            int idx = i;
            string name = initial.Gpu.Engines[i].Name;
            AddRow(name,
                s => idx < s.Gpu.Engines.Count ? Formats.Percent(s.Gpu.Engines[idx].Percent, 0) : "n/d",
                s => idx < s.Gpu.Engines.Count ? s.Gpu.Engines[idx].Percent : 0,
                _ => tone);
        }
    }

    private void BuildRam()
    {
        AddRow(Loc.T("Frequenza"), s => string.IsNullOrWhiteSpace(s.Ram.SpeedText) ? "n/d" : s.Ram.SpeedText);
        AddRow(Loc.T("Memoria"), s => Formats.Memory(s.Ram.UsedGb, s.Ram.TotalGb));
    }

    private void BuildDisk(SensorSnapshot initial)
    {
        int count = initial.Disk.Volumes.Count;
        if (count == 0)
        {
            bool available = initial.Disk.Available;
            AddRow(Loc.T("Dischi"), _ => available ? "in attesa…" : "n/d");
            return;
        }
        for (int i = 0; i < count; i++)
        {
            int idx = i;
            VolumeInfo volume = initial.Disk.Volumes[i];
            AddRow($"{volume.Name} · {volume.TotalGb:0.0} GB",
                s => idx < s.Disk.Volumes.Count ? $"{s.Disk.Volumes[idx].FreeGb:0.0} GB liberi" : "n/d");
        }
    }

    private void BuildNetwork()
    {
        AddRow(Loc.T("Adattatore"), s => string.IsNullOrWhiteSpace(s.Network.AdapterName) ? "n/d" : s.Network.AdapterName);
        AddRow(Loc.T("Link"), s => Formats.LinkRate(s.Network.LinkBitsPerSecond));
    }

    private void AddRow(string label, Func<SensorSnapshot, string> value,
        Func<SensorSnapshot, double>? percent = null, Func<SensorSnapshot, Color>? color = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        TextBlock lab = Fx.Text(label, 9 * _u, ColorUtil.Brush(_p.TextDim));
        lab.VerticalAlignment = VerticalAlignment.Center;
        lab.TextTrimming = TextTrimming.CharacterEllipsis;
        lab.Margin = new Thickness(0, 0, 8 * _u, 0);
        TextBlock val = Fx.Mono("", 9 * _u, ColorUtil.Brush(_p.Text), FontWeights.SemiBold, TextAlignment.Right);
        val.VerticalAlignment = VerticalAlignment.Center;
        val.Margin = new Thickness(10 * _u, 0, 0, 0);
        Grid.SetColumn(val, 1);
        grid.Children.Add(lab);
        grid.Children.Add(val);

        var row = new StackPanel { Margin = new Thickness(0, 0, 0, percent != null ? 5 * _u : 6 * _u) };
        row.Children.Add(grid);

        if (percent != null)
        {
            var track = new Border
            {
                Height = 3 * _u,
                CornerRadius = new CornerRadius(1.5 * _u),
                Background = ColorUtil.Brush(_p.Track),
                Margin = new Thickness(0, 3 * _u, 0, 0),
            };
            var fill = new Border
            {
                Height = 3 * _u,
                CornerRadius = new CornerRadius(1.5 * _u),
                Background = ColorUtil.Brush(_p.Text),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 0,
            };
            var bar = new Grid();
            bar.Children.Add(track);
            bar.Children.Add(fill);
            row.Children.Add(bar);
            var fillBar = new FillBar(bar, fill, 120 * _u);
            _updaters.Add(s =>
            {
                WidgetUi.SetText(val, value(s) ?? "n/d");
                double p = Math.Clamp(percent(s), 0, 100);
                Color tone = color != null ? color(s) : _p.Text;
                var brush = ColorUtil.Brush(tone);
                WidgetUi.SetBrush(val, TextBlock.ForegroundProperty, brush);
                WidgetUi.SetBrush(fill, Border.BackgroundProperty, brush);
                fillBar.SetFraction(p / 100.0);
            });
        }
        else
        {
            _updaters.Add(s => WidgetUi.SetText(val, value(s) ?? "n/d"));
        }
        _body.Children.Add(row);
    }

    private static string Signature(string element, SensorSnapshot snapshot)
    {
        var sb = new StringBuilder(64);
        sb.Append(element);
        switch (element)
        {
            case "cpu":
                sb.Append('|').Append(snapshot.Cpu.Cores.Count);
                for (int i = 0; i < snapshot.Cpu.Cores.Count; i++) sb.Append('|').Append(snapshot.Cpu.Cores[i].Name);
                break;
            case "gpu":
                sb.Append('|').Append(snapshot.Gpu.Available ? 1 : 0).Append('|').Append(snapshot.Gpu.Engines.Count);
                for (int i = 0; i < snapshot.Gpu.Engines.Count; i++) sb.Append('|').Append(snapshot.Gpu.Engines[i].Name);
                break;
            case "disk":
                sb.Append('|').Append(snapshot.Disk.Available ? 1 : 0).Append('|').Append(snapshot.Disk.Volumes.Count);
                for (int i = 0; i < snapshot.Disk.Volumes.Count; i++) sb.Append('|').Append(snapshot.Disk.Volumes[i].Name);
                break;
        }
        return sb.ToString();
    }
}
