using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HWWidgetNext.Models;

namespace HWWidgetNext.Ui.WidgetParts;

/// <summary>
/// Grafico "Consumo" DeepSeek: barre degli ultimi 7 giorni con valore sopra e data
/// sotto. È un composito di una Sparkline (Bars, auto-scala) e due righe di etichette
/// aggiornate solo quando cambiano i giorni, non a ogni tick.
/// </summary>
internal sealed class DeepSeekDailyChart : StackPanel
{
    private const double ChartWindowSeconds = 7 * 86400 + 1;

    private readonly Palette _p;
    private readonly SeriesBuffer _series;
    private readonly Sparkline _bars;
    private readonly Grid _values;
    private readonly Grid _dates;
    private readonly double _fontSize;
    private bool _synced;
    private ulong _signature;

    public Sparkline Bars => _bars;

    public DeepSeekDailyChart(WidgetSeriesStore store, Palette palette, double u, double heightScale,
        double extraGraphHeight, Color accent)
    {
        _p = palette;
        _series = store.Get("ds.days");
        _fontSize = Math.Max(6.5, 7.5 * u);
        Orientation = Orientation.Vertical;

        _values = new Grid { Margin = new Thickness(0, 0, 0, 2 * u) };
        _bars = new Sparkline
        {
            Series = _series,
            GraphStyle = GraphStyle.Bars,
            VMax = 0,
            WindowSeconds = ChartWindowSeconds,
            StrokeA = ColorUtil.Brush(accent),
            BaselineBrush = ColorUtil.Brush(palette.Track),
            Height = Math.Max(8, 34 * u * heightScale + extraGraphHeight),
            Margin = new Thickness(0, 2 * u, 0, 0),
        };
        _dates = new Grid();
        Children.Add(_values);
        Children.Add(_bars);
        Children.Add(_dates);
    }

    public void Update(IReadOnlyList<DeepSeekDay> allDays)
    {
        int count = allDays.Count;
        int from = count > 7 ? count - 7 : 0;
        int n = count - from;
        ulong sig = 14695981039346656037UL;
        unchecked
        {
            Mix(ref sig, (ulong)n);
            for (int i = from; i < count; i++)
            {
                DeepSeekDay day = allDays[i];
                Mix(ref sig, (ulong)day.Date.DayNumber);
                Mix(ref sig, (ulong)BitConverter.DoubleToInt64Bits(day.Tokens));
                Mix(ref sig, (ulong)day.Cost.GetHashCode());
                string label = LabelOf(day);
                Mix(ref sig, (ulong)label.Length);
                foreach (char c in label) Mix(ref sig, c);
            }
        }
        if (_synced && sig == _signature) return;
        _synced = true;
        _signature = sig;

        _series.Clear();
        _values.Children.Clear();
        _values.ColumnDefinitions.Clear();
        _dates.Children.Clear();
        _dates.ColumnDefinitions.Clear();
        if (n <= 0)
        {
            _bars.Refresh();
            return;
        }

        DateOnly anchor = allDays[count - 1].Date;
        for (int i = 0; i < n; i++)
        {
            DeepSeekDay day = allDays[from + i];
            _values.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _dates.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var value = Fx.Text(Formats.ChartLabel(day.Tokens), _fontSize, ColorUtil.Brush(_p.TextDim),
                align: TextAlignment.Center);
            value.TextTrimming = TextTrimming.CharacterEllipsis;
            value.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(value, i);
            _values.Children.Add(value);

            var date = Fx.Text(LabelOf(day), _fontSize, ColorUtil.Brush(_p.TextDim), align: TextAlignment.Center);
            date.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(date, i);
            _dates.Children.Add(date);

            // Timestamp consecutivi (1 giorno) così la finestra di 7 giorni include sempre
            // esattamente le ultime 7 voci, anche se il backend salta un giorno.
            DateTime ts = anchor.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)
                .AddDays(i - (n - 1));
            _series.Push(ts, day.Tokens);
        }
        _bars.Refresh();
    }

    private static string LabelOf(DeepSeekDay day)
    {
        if (!string.IsNullOrWhiteSpace(day.Label)) return day.Label;
        return day.Date.ToString("dd/MM", CultureInfo.CurrentCulture);
    }

    private static void Mix(ref ulong hash, ulong value)
    {
        unchecked
        {
            hash ^= value;
            hash *= 1099511628211UL;
        }
    }
}
