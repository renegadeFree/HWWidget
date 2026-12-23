using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using HWWidgetNext.Models;
using GraphStyleKind = HWWidgetNext.Models.GraphStyle;

namespace HWWidgetNext.Ui;

/// <summary>
/// Grafico minimale del widget. Quattro stili reali (Area, Line, Bars, Step), finestra
/// temporale in secondi, auto-scala o VMax fisso, gradiente area, dissolvenza laterale
/// e barre arrotondate. Penne e gradienti sono congelati e condivisi tramite cache.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    public const int MaxBars = 60;

    private static readonly ConcurrentDictionary<(uint Argb, int Thickness), Pen> PenCache = new();
    private static readonly ConcurrentDictionary<uint, LinearGradientBrush> AreaCache = new();
    private static readonly LinearGradientBrush EdgeMask = CreateEdgeMask();

    private SeriesBuffer? _series;
    private double _windowSeconds = 60;
    private GraphStyleKind _graphStyle = GraphStyleKind.Area;
    private Brush _strokeA = ColorUtil.Brush(Color.FromRgb(0x4C, 0xC2, 0xFF));
    private Brush _strokeB = Brushes.Transparent;
    private double _vMax = 100;
    private Brush _baselineBrush = ColorUtil.Brush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
    private bool _showBaseline = true;
    private Point[] _points = Array.Empty<Point>();
    private double[] _barA = Array.Empty<double>();
    private double[] _barB = Array.Empty<double>();

    public Sparkline()
    {
        Focusable = false;
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public SeriesBuffer? Series
    {
        get => _series;
        set { if (!ReferenceEquals(_series, value)) { _series = value; InvalidateVisual(); } }
    }

    /// <summary>Finestra visibile in secondi, misurata a ritroso dall'ultimo timestamp (0/infinito = tutte).</summary>
    public double WindowSeconds
    {
        get => _windowSeconds;
        set { double v = double.IsNaN(value) ? 60 : Math.Max(0, value); if (Math.Abs(v - _windowSeconds) > 0.0001) { _windowSeconds = v; InvalidateVisual(); } }
    }

    public GraphStyleKind GraphStyle
    {
        get => _graphStyle;
        set { if (_graphStyle != value) { _graphStyle = value; InvalidateVisual(); } }
    }

    public Brush StrokeA
    {
        get => _strokeA;
        set { if (!ReferenceEquals(_strokeA, value) && value != null) { _strokeA = value; InvalidateVisual(); } }
    }

    public Brush StrokeB
    {
        get => _strokeB;
        set { if (!ReferenceEquals(_strokeB, value) && value != null) { _strokeB = value; InvalidateVisual(); } }
    }

    /// <summary>0 = auto-scala (massimo visibile * 1.15).</summary>
    public double VMax
    {
        get => _vMax;
        set { double v = double.IsFinite(value) ? Math.Max(0, value) : 0; if (Math.Abs(v - _vMax) > 0.0001) { _vMax = v; InvalidateVisual(); } }
    }

    public Brush BaselineBrush
    {
        get => _baselineBrush;
        set { if (!ReferenceEquals(_baselineBrush, value) && value != null) { _baselineBrush = value; InvalidateVisual(); } }
    }

    public bool ShowBaseline
    {
        get => _showBaseline;
        set { if (_showBaseline != value) { _showBaseline = value; InvalidateVisual(); } }
    }

    public int VisibleSampleCount => _series?.CountInWindow(_windowSeconds) ?? 0;
    public int Count => _series?.Count ?? 0;

    public void Refresh() => InvalidateVisual();

    public void Clear()
    {
        _series?.Clear();
        InvalidateVisual();
    }

    /// <summary>Accoda un campione con timestamp; equivalente a Series.Push + Refresh.</summary>
    public void Push(DateTime timestampUtc, double a, double b = double.NaN)
    {
        if (_series == null) return;
        _series.Push(timestampUtc, a, b);
        InvalidateVisual();
    }

    /// <summary>Accoda un campione con timestamp automatico (comodità per test e demo).</summary>
    public void Push(double a, double b = double.NaN)
    {
        if (_series == null) return;
        _series.Push(a, b);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        DrawingContext dc = drawingContext;
        double w = ActualWidth, h = ActualHeight;
        if (w < 3 || h < 3 || _series == null) return;
        SeriesBuffer s = _series;
        if (s.Count == 0) return;

        double ws = _windowSeconds;
        int vis = s.CountInWindow(ws);
        if (vis <= 0) return;
        int start = s.Count - vis;
        double max = s.WindowMax(ws, out bool anyB);
        double vmax = _vMax > 0 ? _vMax : max * 1.15;
        if (!double.IsFinite(vmax) || vmax <= 0) vmax = 1;
        bool dual = anyB && !IsTransparent(_strokeB);

        if (_graphStyle == GraphStyleKind.Bars)
        {
            DrawBars(dc, s, start, vis, w, h, vmax, dual);
            return;
        }

        dc.PushOpacityMask(EdgeMask);
        if (_showBaseline)
            dc.DrawLine(PenFor(_baselineBrush, 1.0), new Point(0, h - 0.5), new Point(w, h - 0.5));

        if (vis == 1)
        {
            SeriesSample one = s[start];
            double y = MapY(one.A, vmax, h);
            dc.DrawEllipse(_strokeA, null, new Point(w * 0.5, y), 1.6, 1.6);
            dc.Pop();
            return;
        }

        long t0 = s[start].TimestampUtc.Ticks;
        long t1 = s[start + vis - 1].TimestampUtc.Ticks;
        double span = t1 - t0;
        bool area = _graphStyle == GraphStyleKind.Area;
        bool step = _graphStyle == GraphStyleKind.Step;

        if (_points.Length < vis) _points = new Point[vis];
        for (int i = 0; i < vis; i++)
        {
            SeriesSample sample = s[start + i];
            double x = span > 0 ? (sample.TimestampUtc.Ticks - t0) / span * w : i * w / (vis - 1);
            _points[i] = new Point(x, MapY(sample.A, vmax, h));
        }
        StreamGeometry geoA = BuildLineGeometry(_points, vis, step, area, h);
        if (area && _strokeA is SolidColorBrush solidA)
            dc.DrawGeometry(AreaGradient(solidA.Color), null, geoA);
        dc.DrawGeometry(null, PenFor(_strokeA, 1.4), geoA);

        if (dual)
        {
            for (int i = 0; i < vis; i++)
            {
                SeriesSample sample = s[start + i];
                double v = double.IsNaN(sample.B) ? 0 : sample.B;
                double x = span > 0 ? (sample.TimestampUtc.Ticks - t0) / span * w : i * w / (vis - 1);
                _points[i] = new Point(x, MapY(v, vmax, h));
            }
            StreamGeometry geoB = BuildLineGeometry(_points, vis, step, false, h);
            dc.DrawGeometry(null, PenFor(_strokeB, 1.4), geoB);
        }
        dc.Pop();
    }

    private static double MapY(double value, double vmax, double h)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) value = 0;
        double f = Math.Clamp(value / vmax, 0, 1);
        return h - f * (h - 2) - 1;
    }

    private static StreamGeometry BuildLineGeometry(Point[] points, int count, bool step, bool fill, double h)
    {
        var geo = new StreamGeometry();
        using (StreamGeometryContext ctx = geo.Open())
        {
            ctx.BeginFigure(points[0], fill, false);
            if (step)
            {
                for (int i = 1; i < count; i++)
                {
                    ctx.LineTo(new Point(points[i].X, points[i - 1].Y), true, false);
                    ctx.LineTo(points[i], true, false);
                }
            }
            else
            {
                ctx.PolyLineTo(new ArraySegment<Point>(points, 1, count - 1), true, false);
            }
            if (fill)
            {
                ctx.LineTo(new Point(points[count - 1].X, h), false, false);
                ctx.LineTo(new Point(points[0].X, h), false, false);
            }
        }
        geo.Freeze();
        return geo;
    }

    private void DrawBars(DrawingContext dc, SeriesBuffer s, int start, int vis, double w, double h, double vmax, bool dual)
    {
        int bars = Math.Min(MaxBars, Math.Max(1, vis));
        if (_barA.Length < bars) _barA = new double[bars];
        if (_barB.Length < bars) _barB = new double[bars];

        bool anyB = false;
        for (int i = 0; i < bars; i++)
        {
            int from = start + (int)((long)i * vis / bars);
            int to = start + (int)((long)(i + 1) * vis / bars);
            if (to <= from) to = from + 1;
            double maxA = 0, maxB = 0;
            for (int j = from; j < to && j < s.Count; j++)
            {
                SeriesSample sample = s[j];
                if (double.IsFinite(sample.A) && sample.A > maxA) maxA = sample.A;
                if (!double.IsNaN(sample.B))
                {
                    anyB = true;
                    if (double.IsFinite(sample.B) && sample.B > maxB) maxB = sample.B;
                }
            }
            _barA[i] = maxA;
            _barB[i] = maxB;
        }
        dual &= anyB;

        double slot = w / bars;
        Brush brushA = BarBrush(_strokeA);
        Brush brushB = BarBrush(_strokeB);
        dc.PushOpacityMask(EdgeMask);

        for (int i = 0; i < bars; i++)
        {
            double bhA = Math.Max(1, Math.Clamp(_barA[i] / vmax, 0, 1) * (h - 2));
            double xA, bwA, xB = 0, bwB = 0;
            if (dual)
            {
                double inner = slot * 0.78;
                double gap = Math.Min(3.0, inner * 0.12);
                double bw = Math.Max(1.0, (inner - gap) / 2.0);
                if (bars == 1)
                {
                    bw = Math.Min(bw, 10.0);
                    inner = bw * 2 + gap;
                }
                xA = i * slot + (slot - inner) / 2.0;
                bwA = bw;
                xB = xA + bw + gap;
                bwB = bw;
            }
            else
            {
                bwA = Math.Max(1.0, slot * 0.62);
                if (bars == 1) bwA = Math.Min(bwA, 28.0);
                xA = i * slot + (slot - bwA) / 2.0;
                xB = xA;
                bwB = bwA;
            }
            dc.DrawRoundedRectangle(brushA, null, new Rect(xA, h - bhA, bwA, bhA),
                Math.Min(Math.Min(bwA, bhA) / 2, 4.0), Math.Min(Math.Min(bwA, bhA) / 2, 4.0));
            if (!dual) continue;
            double bhB = Math.Max(1, Math.Clamp(_barB[i] / vmax, 0, 1) * (h - 2));
            dc.DrawRoundedRectangle(brushB, null, new Rect(xB, h - bhB, bwB, bhB),
                Math.Min(Math.Min(bwB, bhB) / 2, 4.0), Math.Min(Math.Min(bwB, bhB) / 2, 4.0));
        }
        dc.Pop();
    }

    private static bool IsTransparent(Brush? brush)
    {
        if (brush == null) return true;
        return brush is SolidColorBrush s && s.Color.A == 0;
    }

    private static Brush BarBrush(Brush stroke)
    {
        if (stroke is SolidColorBrush sc)
            return ColorUtil.Brush(Color.FromArgb(0xCC, sc.Color.R, sc.Color.G, sc.Color.B));
        return stroke;
    }

    private static Pen PenFor(Brush brush, double thickness)
    {
        if (brush is SolidColorBrush sc)
        {
            Color c = sc.Color;
            uint argb = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            int t = (int)Math.Round(thickness * 100);
            return PenCache.GetOrAdd((argb, t), static key =>
            {
                Color kc = Color.FromArgb((byte)(key.Argb >> 24), (byte)(key.Argb >> 16), (byte)(key.Argb >> 8), (byte)key.Argb);
                var pen = new Pen(ColorUtil.Brush(kc), key.Thickness / 100.0)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Flat,
                    EndLineCap = PenLineCap.Flat,
                };
                pen.Freeze();
                return pen;
            });
        }
        var fallback = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
        if (brush.IsFrozen) fallback.Freeze();
        return fallback;
    }

    private static LinearGradientBrush AreaGradient(Color c)
    {
        uint key = ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        return AreaCache.GetOrAdd(key, static k =>
        {
            byte r = (byte)(k >> 16), g = (byte)(k >> 8), b = (byte)k;
            var brush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
            };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x5E, r, g, b), 0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, r, g, b), 0.75));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, r, g, b), 1));
            brush.Freeze();
            return brush;
        });
    }

    private static LinearGradientBrush CreateEdgeMask()
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
        };
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 0.00));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), 0.07));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.20));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.80));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF), 0.93));
        g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 1.00));
        g.Freeze();
        return g;
    }
}
