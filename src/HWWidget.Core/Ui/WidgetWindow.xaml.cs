using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using HWWidgetNext.Services.Sensors;
using WF = System.Windows.Forms;

namespace HWWidgetNext.Ui;

/// <summary>
/// Finestra widget: chrome personalizzato, posizione in pixel fisici per monitor,
/// ridimensionamento manuale, materiali, menu contestuale e aggiornamento in place.
/// </summary>
public partial class WidgetWindow : Window
{
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020;

    private readonly AppController _app;
    private WidgetConfig _config;
    private Palette _palette;
    private readonly WidgetSeriesStore _series = new();
    private WidgetView? _view;
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private readonly DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(140) };
    private readonly DispatcherTimer _desktopWatch = new() { Interval = TimeSpan.FromSeconds(3) };
    private double _naturalHeight;
    private double _previousNatural;
    private double _fit = 1;
    private double _available;
    private bool _restored;
    private IntPtr _hwnd;
    private HwndSource? _source;
    private DateTime _lastUi = DateTime.MinValue;
    private DetailKind _openDetail = DetailKind.None;
    private bool _inRebuild;
    private bool _closing;

    public event Action<WidgetWindow>? CloseRequested;

    public WidgetConfig Config => _config;
    public string InstanceId => _config.Id;
    public double IntervalSeconds => _config.IntervalSeconds;
    public bool SoftwareRender => _config.SoftwareRender;
    public bool NeedsAi => _config.ShowAi || _config.ShowDeepSeek;
    public bool IsClickThrough => _config.ClickThrough;
    public DetailKind OpenDetail => _openDetail;

    internal double ProbeNatural => _naturalHeight;
    internal double ProbeFit => _fit;
    internal double ProbeAvailable => _available;
    internal WidgetView? ProbeView => _view;

    public WidgetWindow(AppController app, WidgetConfig config)
    {
        _app = app;
        _config = config.Sanitized();
        _palette = Palette.For(_config.Theme);
        InitializeComponent();
        var icon = AppIcon.Wpf();
        if (icon != null) Icon = icon;
        Title = Loc.T("HW Widget");
        Background = Brushes.Transparent;
        Foreground = ColorUtil.Brush(_palette.Text);
        Width = _config.Width;
        Height = _config.Height;
        Topmost = _config.Topmost;

        RebuildView(grow: false);
        ApplySurface();

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SavePosition(); };
        _resizeTimer.Tick += (_, _) =>
        {
            _resizeTimer.Stop();
            if (!_inRebuild) RebuildView(grow: false);
        };
        _desktopWatch.Tick += (_, _) =>
        {
            if (!_config.KeepOnDesktop || _hwnd == IntPtr.Zero) return;
            var shell = DesktopShell();
            if (shell != IntPtr.Zero && Native.GetWindow(_hwnd, Native.GW_OWNER) != shell)
                SetDesktopOwner(true);
        };

        LocationChanged += (_, _) => ScheduleSave();
        SizeChanged += (_, _) =>
        {
            if (_inRebuild) return;
            _resizeTimer.Stop();
            _resizeTimer.Start();
        };
        Deactivated += (_, _) => ApplyBackdrop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _app.SyncSampling();
                if (_view != null) _view.Bind(_app.Sensors.Current, pushSamples: false);
            }
            else
            {
                _app.SyncSampling();
            }
        };
        Closed += OnWindowClosed;
    }

    public void RequestClose() => CloseRequested?.Invoke(this);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        if (_source?.CompositionTarget != null) _source.CompositionTarget.BackgroundColor = Colors.Transparent;

        RestorePosition();
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        _ = Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        ApplyBackdrop();
        if (_config.ClickThrough) ApplyClickThrough(true);
        if (_config.KeepOnDesktop) SetDesktopOwner(true);
        if (_config.KeepOnDesktop) _desktopWatch.Start();
    }

    // ------------------------------------------------------------------ view / layout

    private double InnerWidth() =>
        Math.Max(60, Host.ActualWidth > 10 ? Host.ActualWidth : _config.Width - 26);

    private double InnerHeight()
    {
        double h = ActualHeight > 10 ? ActualHeight : _config.Height;
        return Math.Max(40, h - Root.Padding.Top - Root.Padding.Bottom
                           - Root.BorderThickness.Top - Root.BorderThickness.Bottom);
    }

    private static double Measured(WidgetView view, double width)
    {
        view.Root.Measure(new Size(width, double.PositiveInfinity));
        return view.Root.DesiredSize.Height;
    }

    private static void DisposeView(WidgetView? view)
    {
        try { view?.Dispose(); } catch { }
    }

    /// <summary>Ricrea la vista (solo su cambio struttura/resize), mantenendo le serie storiche.</summary>
    internal void RebuildView(bool grow = false)
    {
        if (_inRebuild || _closing) return;
        _inRebuild = true;
        try
        {
            double innerW = InnerWidth();
            double avail = InnerHeight() - 4;
            var naturalView = new WidgetView(_config, _palette, _series, innerW);
            double natural = Measured(naturalView, innerW);

            bool taller = natural > _previousNatural + 0.5;
            if (grow && natural > avail + 0.5 && (taller || _fit >= 0.999))
            {
                Height = Math.Max(MinHeight, Math.Min(FitHeightFrom(natural), RoomBelow()));
                UpdateLayout();
                avail = InnerHeight() - 4;
            }
            _previousNatural = natural;
            _naturalHeight = natural;
            _available = avail;

            WidgetView chosen;
            if (natural > avail + 0.5)
            {
                DisposeView(naturalView);
                double fit = Math.Clamp(avail / natural, 0.2, 1);
                WidgetView? fits = null;
                double fitsFit = 0.2;
                for (int pass = 0; pass < 4; pass++)
                {
                    var candidate = new WidgetView(_config, _palette, _series, innerW, fit);
                    double h = Measured(candidate, innerW);
                    if (h <= avail + 0.5)
                    {
                        DisposeView(fits);
                        fits = candidate;
                        fitsFit = fit;
                        if (avail - h <= 1) break;
                        fit = Math.Min(1, fit * avail / h);
                    }
                    else
                    {
                        DisposeView(candidate);
                        fit = Math.Max(0.2, fit * avail / h);
                    }
                }
                chosen = fits ?? new WidgetView(_config, _palette, _series, innerW, fitsFit);
                _fit = fitsFit;
            }
            else
            {
                _fit = 1;
                double free = avail - natural;
                WidgetView? expanded = null;
                if (naturalView.GraphCount > 0 && free > 0.5)
                {
                    double p1 = free / naturalView.GraphCount;
                    var probe1 = new WidgetView(_config, _palette, _series, innerW, 1, p1);
                    double g1 = Measured(probe1, innerW) - natural;
                    var probe2 = new WidgetView(_config, _palette, _series, innerW, 1, p1 * 2);
                    double g2 = Measured(probe2, innerW) - natural;
                    DisposeView(probe1);
                    DisposeView(probe2);
                    double k = (g2 - g1) / p1;
                    double per = k > 0.05 ? Math.Max(0, (free - g1 + k * p1) / k) : 0;
                    if (per > 0) expanded = new WidgetView(_config, _palette, _series, innerW, 1, per);
                }
                if (expanded != null)
                {
                    DisposeView(naturalView);
                    chosen = expanded;
                }
                else chosen = naturalView;
            }

            var old = _view;
            if (old != null)
            {
                old.RefreshRequested -= OnRefreshRequested;
                old.DetailDemandChanged -= OnDetailDemandChanged;
            }
            _view = chosen;
            _view.RefreshRequested += OnRefreshRequested;
            _view.DetailDemandChanged += OnDetailDemandChanged;
            Host.Content = _view.Root;
            Loc.Apply(this);
            _view.Bind(_app.Sensors.Current, pushSamples: false);
            if (old != null && !ReferenceEquals(old, _view))
            {
                try { old.Dispose(); } catch { }
            }
            if (_openDetail != DetailKind.None) SetDetailDemand(DetailKind.None);
        }
        finally { _inRebuild = false; }
    }

    private void OnRefreshRequested() => _app.RefreshAi();

    private void OnDetailDemandChanged(DetailKind kind, bool open)
    {
        if (open) SetDetailDemand(kind);
        else if (_openDetail == kind || kind == DetailKind.None) SetDetailDemand(DetailKind.None);
    }

    private void SetDetailDemand(DetailKind kind)
    {
        if (_openDetail == kind) return;
        _openDetail = kind;
        _app.UpdateDetailDemand(_config.Id, kind);
    }

    private void OnSnapshot(SensorSnapshot snapshot)
    {
        if (!IsVisible || _closing || _view == null) return;
        var now = DateTime.UtcNow;
        if ((now - _lastUi).TotalSeconds < _config.IntervalSeconds - 0.02) return;
        _lastUi = now;
        _view.Bind(snapshot);
    }

    /// <summary>Chiamato da AppController sul thread UI per ogni snapshot del sampler.</summary>
    internal void DeliverSnapshot(SensorSnapshot snapshot) => OnSnapshot(snapshot);

    // ------------------------------------------------------------------ surface

    private double LegacyAcrylicAlpha() => Math.Clamp(0.01 + 0.89 * Math.Clamp(_config.PanelOpacity, 0, 1), 0, 1);

    private void ApplySurface()
    {
        if (Root == null) return;
        double alpha = _config.Backdrop switch
        {
            BackdropKind.None => Math.Max(_config.PanelOpacity, 0.85),
            BackdropKind.Blur => Math.Clamp(LegacyAcrylicAlpha() * 0.45, 0, 0.9),
            _ => _config.PanelOpacity,
        };
        Root.Background = ColorUtil.Brush(ColorUtil.WithAlpha(_palette.Panel, alpha));
        Root.BorderBrush = ColorUtil.Brush(_palette.PanelBorder);
    }

    private void ApplyBackdrop()
    {
        if (_hwnd == IntPtr.Zero) { ApplySurface(); return; }
        Backdrop.Apply(_hwnd, _config.Backdrop, _palette);
        if (_config.Backdrop == BackdropKind.Blur)
        {
            double legacy = LegacyAcrylicAlpha();
            byte tintAlpha = (byte)Math.Round(Math.Clamp(legacy * 0.55, 0, 1) * 255);
            Native.ApplyAccent(_hwnd,
                legacy <= 0.02 ? Native.ACCENT_ENABLE_BLURBEHIND : Native.ACCENT_ENABLE_ACRYLICBLURBEHIND,
                Native.Abgr(tintAlpha, _palette.Panel.R, _palette.Panel.G, _palette.Panel.B));
        }
        ApplySurface();
    }

    // ------------------------------------------------------------------ geometry

    private void RestorePosition()
    {
        if (_hwnd == IntPtr.Zero) return;
        _restored = true;
        var screens = WF.Screen.AllScreens;
        if (!_config.HasPosition)
        {
            var wa = WF.Screen.PrimaryScreen!.WorkingArea;
            UpdateLayout();
            Native.GetWindowRect(_hwnd, out var r);
            Native.SetWindowPos(_hwnd, IntPtr.Zero, wa.Right - (r.Right - r.Left) - 24, wa.Top + 24, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Height = Math.Max(MinHeight, FitHeightFrom(_naturalHeight));
            UpdateLayout();
            SavePosition();
            RebuildView(grow: false);
            return;
        }

        var scr = Array.Find(screens, x => x.DeviceName == _config.Monitor)
                  ?? Array.Find(screens, x => x.Primary) ?? screens[0];
        var wa2 = scr.WorkingArea;
        Width = Math.Max(_config.Width, MinWidth);
        Height = Math.Max(_config.Height, MinHeight);
        UpdateLayout();
        double dpi = Math.Max(1, Native.GetDpiForWindow(_hwnd) / 96.0);
        double wDip = ActualWidth > 10 ? ActualWidth : Width;
        double hDip = ActualHeight > 10 ? ActualHeight : Height;
        int pw = (int)Math.Ceiling(wDip * dpi), ph = (int)Math.Ceiling(hDip * dpi);
        int x = (int)Math.Clamp(wa2.X + _config.OffsetX, wa2.X, Math.Max(wa2.X, wa2.X + wa2.Width - pw));
        int y = (int)Math.Clamp(wa2.Y + _config.OffsetY, wa2.Y, Math.Max(wa2.Y, wa2.Y + wa2.Height - ph));
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private double FitHeightFrom(double natural)
    {
        double h = natural + Root.Padding.Top + Root.Padding.Bottom
                     + Root.BorderThickness.Top + Root.BorderThickness.Bottom + 6;
        var scr = _hwnd != IntPtr.Zero ? WF.Screen.FromHandle(_hwnd) : WF.Screen.PrimaryScreen!;
        return Math.Min(h, scr.WorkingArea.Height - 40);
    }

    private double RoomBelow()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r)) return FitHeightFrom(_naturalHeight);
        var scr = WF.Screen.FromHandle(_hwnd);
        double dpi = Math.Max(1, Native.GetDpiForWindow(_hwnd) / 96.0);
        return Math.Max(MinHeight, (scr.WorkingArea.Bottom - r.Top) / dpi);
    }

    private void ClampToScreen()
    {
        if (_hwnd == IntPtr.Zero || !Native.GetWindowRect(_hwnd, out var r)) return;
        var wa = WF.Screen.FromHandle(_hwnd).WorkingArea;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        int x = Math.Clamp(r.Left, wa.X, Math.Max(wa.X, wa.Right - w));
        int y = Math.Clamp(r.Top, wa.Y, Math.Max(wa.Y, wa.Bottom - h));
        if (x == r.Left && y == r.Top) return;
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    public void SavePosition()
    {
        if (_closing || _hwnd == IntPtr.Zero || !_restored) return;
        if (!Native.GetWindowRect(_hwnd, out var r)) return;
        var scr = WF.Screen.FromHandle(_hwnd);
        _config.Monitor = scr.DeviceName;
        _config.OffsetX = r.Left - scr.WorkingArea.X;
        _config.OffsetY = r.Top - scr.WorkingArea.Y;
        _config.Width = ActualWidth > 10 ? ActualWidth : Width;
        _config.Height = ActualHeight > 10 ? ActualHeight : Height;
        _config.HasPosition = true;
        _app.Settings.Save(_config);
    }

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public void MoveToMonitor(string device)
    {
        var scr = Array.Find(WF.Screen.AllScreens, s => s.DeviceName == device);
        if (scr == null || _hwnd == IntPtr.Zero) return;
        Native.GetWindowRect(_hwnd, out var r);
        var wa = scr.WorkingArea;
        int w = Math.Min(r.Right - r.Left, wa.Width), h = Math.Min(r.Bottom - r.Top, wa.Height);
        int x = Math.Clamp(r.Left, wa.X, Math.Max(wa.X, wa.X + wa.Width - w));
        int y = Math.Clamp(r.Top, wa.Y, Math.Max(wa.Y, wa.Y + wa.Height - h));
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, w, h, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        SavePosition();
    }

    private void ResetPosition()
    {
        _config.HasPosition = false;
        RestorePosition();
        SavePosition();
    }

    // ------------------------------------------------------------------ config / actions

    public void ApplyConfig(bool grow = true)
    {
        _config.Sanitized();
        _palette = Palette.For(_config.Theme);
        Foreground = ColorUtil.Brush(_palette.Text);
        Topmost = _config.Topmost;
        if (_hwnd != IntPtr.Zero)
        {
            ApplyClickThrough(_config.ClickThrough);
            SetDesktopOwner(_config.KeepOnDesktop);
            _desktopWatch.Stop();
            if (_config.KeepOnDesktop) _desktopWatch.Start();
        }
        RebuildView(grow);
        ApplyBackdrop();
        _app.Settings.Save(_config);
        _app.SyncSampling();
        _app.NotifyConfigChanged(this);
    }

    public void SetWindowSize(double? width = null, double? height = null)
    {
        if (width.HasValue) Width = Math.Max(MinWidth, Math.Clamp(width.Value, MinWidth, 4000));
        if (height.HasValue) Height = Math.Max(MinHeight, Math.Clamp(height.Value, MinHeight, 2000));
        UpdateLayout();
        ClampToScreen();
        RebuildView(grow: false);
        ScheduleSave();
    }

    public void FitHeightNow()
    {
        Height = Math.Max(MinHeight, FitHeightFrom(_naturalHeight));
        ClampToScreen();
        UpdateLayout();
        RebuildView(grow: false);
        SavePosition();
    }

    public void BringToFront()
    {
        Show();
        Activate();
        Topmost = true;
        Topmost = _config.Topmost;
    }

    public void SetVisible(bool visible)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetVisible(visible))); return; }
        if (visible) Show(); else Hide();
    }

    public void SetClickThrough(bool on)
    {
        _config.ClickThrough = on;
        ApplyClickThrough(on);
        ApplyBackdrop();
        _app.Settings.Save(_config);
        _app.NotifyClickThroughChanged();
    }

    private void ApplyClickThrough(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        int ex = Native.GetWindowLong(_hwnd, Native.GWL_EXSTYLE);
        ex = on ? ex | Native.WS_EX_TRANSPARENT : ex & ~Native.WS_EX_TRANSPARENT;
        _ = Native.SetWindowLong(_hwnd, Native.GWL_EXSTYLE, ex);
    }

    public void ToggleClickThrough() => SetClickThrough(!_config.ClickThrough);

    public void SetKeepOnDesktop(bool on)
    {
        _config.KeepOnDesktop = on;
        SetDesktopOwner(on);
        _desktopWatch.Stop();
        if (on) _desktopWatch.Start();
        _app.Settings.Save(_config);
    }

    private void SetDesktopOwner(bool on)
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, on ? DesktopShell() : IntPtr.Zero);
    }

    internal static IntPtr DesktopShell()
    {
        IntPtr progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero && Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            return progman;
        IntPtr worker = IntPtr.Zero;
        while ((worker = Native.FindWindowEx(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
            if (Native.FindWindowEx(worker, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                return worker;
        return progman;
    }

    // ------------------------------------------------------------------ win32 hook + manual resize

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_config.KeepOnDesktop && msg == WM_SYSCOMMAND && ((long)wParam & 0xFFF0) == SC_MINIMIZE)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_NCCALCSIZE && wParam != IntPtr.Zero)
        {
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == WM_NCHITTEST && _config.ClickThrough)
        {
            handled = true;
            return (IntPtr)(-1);
        }
        return IntPtr.Zero;
    }

    private const int EdgeLeft = 1, EdgeTop = 2, EdgeRight = 4, EdgeBottom = 8;
    private int _resizeEdge;
    private Native.RECT _resizeStart;
    private Native.POINT _resizeCursor;

    private int EdgeAt(Point p)
    {
        const double margin = 7;
        int edge = 0;
        if (p.X <= margin) edge |= EdgeLeft;
        if (p.Y <= margin) edge |= EdgeTop;
        if (p.X >= ActualWidth - margin) edge |= EdgeRight;
        if (p.Y >= ActualHeight - margin) edge |= EdgeBottom;
        return edge;
    }

    private void StartResize(int edge)
    {
        _resizeEdge = edge;
        Native.GetWindowRect(_hwnd, out _resizeStart);
        Native.GetCursorPos(out _resizeCursor);
        CaptureMouse();
        PreviewMouseMove += ResizeMove;
        PreviewMouseLeftButtonUp += ResizeEnd;
    }

    private void ResizeMove(object sender, MouseEventArgs e)
    {
        if (_resizeEdge == 0) return;
        Native.GetCursorPos(out var cur);
        int dx = cur.X - _resizeCursor.X, dy = cur.Y - _resizeCursor.Y;
        var r = _resizeStart;
        int l = r.Left, t = r.Top, rr = r.Right, bb = r.Bottom;
        if ((_resizeEdge & EdgeLeft) != 0) l += dx;
        if ((_resizeEdge & EdgeTop) != 0) t += dy;
        if ((_resizeEdge & EdgeRight) != 0) rr += dx;
        if ((_resizeEdge & EdgeBottom) != 0) bb += dy;
        double dpi = Math.Max(1, Native.GetDpiForWindow(_hwnd) / 96.0);
        int minW = (int)(MinWidth * dpi), minH = (int)(MinHeight * dpi);
        if (rr - l < minW) { if ((_resizeEdge & EdgeLeft) != 0) l = rr - minW; else rr = l + minW; }
        if (bb - t < minH) { if ((_resizeEdge & EdgeTop) != 0) t = bb - minH; else bb = t + minH; }
        _inRebuild = true;
        try
        {
            Width = Math.Max(MinWidth, (rr - l) / dpi);
            Height = Math.Max(MinHeight, (bb - t) / dpi);
            if ((_resizeEdge & (EdgeLeft | EdgeTop)) != 0)
                Native.SetWindowPos(_hwnd, IntPtr.Zero, l, t, 0, 0,
                    Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        finally { _inRebuild = false; }
    }

    private void ResizeEnd(object sender, MouseButtonEventArgs e)
    {
        PreviewMouseMove -= ResizeMove;
        PreviewMouseLeftButtonUp -= ResizeEnd;
        ReleaseMouseCapture();
        _resizeEdge = 0;
        SavePosition();
        RebuildView(grow: false);
    }

    private void OnRootMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.Locked || e.LeftButton != MouseButtonState.Pressed) return;
        int edge = EdgeAt(e.GetPosition(this));
        if (edge != 0)
        {
            StartResize(edge);
            e.Handled = true;
            return;
        }
        try { DragMove(); } catch { }
        SavePosition();
    }

    // ------------------------------------------------------------------ context menu

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_config.ClickThrough) return;
        var menu = BuildContextMenu();
        menu.Resources = MenuStyles.Create(_palette);
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem Leaf(string header, Action action)
    {
        var mi = new MenuItem { Header = Loc.T(header) };
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Toggle(string header, bool value, Action<bool> set)
    {
        var mi = new MenuItem { Header = Loc.T(header), IsCheckable = true, IsChecked = value };
        mi.Click += (_, _) => set(mi.IsChecked);
        return mi;
    }

    private static MenuItem Choose(string header, bool selected, Action action)
    {
        var mi = new MenuItem { Header = Loc.T(header), IsCheckable = true, IsChecked = selected };
        mi.Click += (_, _) => action();
        return mi;
    }

    private static MenuItem Sub(string header, params object[] items)
    {
        var mi = new MenuItem { Header = Loc.T(header) };
        foreach (var item in items) mi.Items.Add(item);
        return mi;
    }

    private void Mutate(Action<WidgetConfig> change, bool rebuild = true)
    {
        change(_config);
        _config.Sanitized();
        if (rebuild) ApplyConfig();
        else
        {
            ApplySurface();
            _app.Settings.Save(_config);
        }
    }

    private ContextMenu BuildContextMenu()
    {
        var content = Sub("Contenuto",
            Toggle("Rete (upload/download)", _config.ShowNetwork, v => Mutate(c => c.ShowNetwork = v)),
            Toggle("CPU", _config.ShowCpu, v => Mutate(c => c.ShowCpu = v)),
            Toggle("GPU", _config.ShowGpu, v => Mutate(c => c.ShowGpu = v)),
            Toggle("RAM", _config.ShowRam, v => Mutate(c => c.ShowRam = v)),
            Toggle("Disco (lettura/scrittura)", _config.ShowDisk, v => Mutate(c => c.ShowDisk = v)),
            new Separator(),
            Leaf("Preset: Tutto", () => ApplyMenuPreset("")),
            Leaf("Preset: solo CPU", () => ApplyMenuPreset("cpu")),
            Leaf("Preset: solo GPU", () => ApplyMenuPreset("gpu")),
            Leaf("Preset: solo RAM", () => ApplyMenuPreset("ram")),
            Leaf("Preset: solo rete", () => ApplyMenuPreset("net")),
            Leaf("Preset: CPU + GPU", () => ApplyMenuPreset("cpugpu")),
            Leaf("Preset: solo AI", () => ApplyMenuPreset("ai")),
            Leaf("Preset: solo DeepSeek", () => ApplyMenuPreset("ds")));

        var layout = Sub("Layout",
            Choose("Righe compatte", _config.Layout == WidgetLayout.Rows, () => Mutate(c => c.Layout = WidgetLayout.Rows)),
            Choose("Card per elemento", _config.Layout == WidgetLayout.Cards, () => Mutate(c => c.Layout = WidgetLayout.Cards)),
            Choose("Tessere (icona + barra)", _config.Layout == WidgetLayout.Tiles, () => Mutate(c => c.Layout = WidgetLayout.Tiles)),
            Choose("Pannello a sezioni (barre)", _config.Layout == WidgetLayout.Panel, () => Mutate(c => c.Layout = WidgetLayout.Panel)),
            Choose("Pannello con grafici", _config.Layout == WidgetLayout.PanelGraph, () => Mutate(c => c.Layout = WidgetLayout.PanelGraph)));

        var graphs = Sub("Grafici",
            Sub("Stile",
                Choose("Area", _config.GraphStyle == GraphStyle.Area, () => Mutate(c => c.GraphStyle = GraphStyle.Area)),
                Choose("Linea", _config.GraphStyle == GraphStyle.Line, () => Mutate(c => c.GraphStyle = GraphStyle.Line)),
                Choose("Barre", _config.GraphStyle == GraphStyle.Bars, () => Mutate(c => c.GraphStyle = GraphStyle.Bars)),
                Choose("Scalini", _config.GraphStyle == GraphStyle.Step, () => Mutate(c => c.GraphStyle = GraphStyle.Step))),
            Sub("Larghezza",
                Leaf("Più stretti  −", () => Mutate(c => c.GraphWidthScale = Math.Clamp(c.GraphWidthScale - 0.2, 0.3, 4))),
                Leaf("Più larghi  +", () => Mutate(c => c.GraphWidthScale = Math.Clamp(c.GraphWidthScale + 0.2, 0.3, 4))),
                Leaf("Normale", () => Mutate(c => c.GraphWidthScale = 1))),
            Sub("Altezza",
                Leaf("Più bassi  −", () => Mutate(c => c.GraphHeightScale = Math.Clamp(c.GraphHeightScale - 0.15, 0.4, 3))),
                Leaf("Più alti  +", () => Mutate(c => c.GraphHeightScale = Math.Clamp(c.GraphHeightScale + 0.15, 0.4, 3))),
                Leaf("Normale", () => Mutate(c => c.GraphHeightScale = 1))),
            Sub("Durata",
                Choose("30 secondi", _config.GraphSeconds == 30, () => Mutate(c => c.GraphSeconds = 30)),
                Choose("1 minuto", _config.GraphSeconds == 60, () => Mutate(c => c.GraphSeconds = 60)),
                Choose("3 minuti", _config.GraphSeconds == 180, () => Mutate(c => c.GraphSeconds = 180)),
                Choose("5 minuti", _config.GraphSeconds == 300, () => Mutate(c => c.GraphSeconds = 300)),
                Choose("10 minuti", _config.GraphSeconds == 600, () => Mutate(c => c.GraphSeconds = 600))));

        var appearance = Sub("Aspetto",
            Sub("Tema",
                Choose("Come Windows", _config.Theme == AppTheme.System, () => Mutate(c => c.Theme = AppTheme.System)),
                Choose("Chiaro", _config.Theme == AppTheme.Light, () => Mutate(c => c.Theme = AppTheme.Light)),
                Choose("Scuro", _config.Theme == AppTheme.Dark, () => Mutate(c => c.Theme = AppTheme.Dark))),
            Sub("Sfondo",
                Choose("Acrylic sfocato (sempre)", _config.Backdrop == BackdropKind.Blur, () => Mutate(c => c.Backdrop = BackdropKind.Blur)),
                Choose("Mica", _config.Backdrop == BackdropKind.Mica, () => Mutate(c => c.Backdrop = BackdropKind.Mica)),
                Choose("Mica Alt", _config.Backdrop == BackdropKind.MicaAlt, () => Mutate(c => c.Backdrop = BackdropKind.MicaAlt)),
                Choose("Acrylic (finestra attiva)", _config.Backdrop == BackdropKind.Acrylic, () => Mutate(c => c.Backdrop = BackdropKind.Acrylic)),
                Choose("Nessuno (pannello pieno)", _config.Backdrop == BackdropKind.None, () => Mutate(c => c.Backdrop = BackdropKind.None))),
            Sub("Opacità pannello",
                Choose("Trasparente 0%", _config.PanelOpacity < 0.05, () => Mutate(c => c.PanelOpacity = 0, false)),
                Choose("25%", Math.Abs(_config.PanelOpacity - 0.25) < 0.01, () => Mutate(c => c.PanelOpacity = 0.25, false)),
                Choose("45%", Math.Abs(_config.PanelOpacity - 0.45) < 0.01, () => Mutate(c => c.PanelOpacity = 0.45, false)),
                Choose("70%", Math.Abs(_config.PanelOpacity - 0.7) < 0.01, () => Mutate(c => c.PanelOpacity = 0.7, false)),
                Choose("100%", Math.Abs(_config.PanelOpacity - 1) < 0.01, () => Mutate(c => c.PanelOpacity = 1, false))),
            Sub("Testo",
                Leaf("Meno  −", () => Mutate(c => c.TextScale = Math.Clamp(c.TextScale - 0.1, 0.6, 2.2))),
                Leaf("Più  +", () => Mutate(c => c.TextScale = Math.Clamp(c.TextScale + 0.1, 0.6, 2.2))),
                Leaf("Normale", () => Mutate(c => c.TextScale = 1))),
            Sub("Righe",
                Leaf("Meno  −", () => Mutate(c => c.RowScale = Math.Clamp(c.RowScale - 0.15, 0.6, 3))),
                Leaf("Più  +", () => Mutate(c => c.RowScale = Math.Clamp(c.RowScale + 0.15, 0.6, 3))),
                Leaf("Normale", () => Mutate(c => c.RowScale = 1))),
            Sub("Scala interfaccia (tutto)",
                Leaf("Riduci  −10%", () => Mutate(c => c.UiScale = Math.Clamp(c.UiScale - 0.1, 0.5, 2.5))),
                Leaf("Aumenta  +10%", () => Mutate(c => c.UiScale = Math.Clamp(c.UiScale + 0.1, 0.5, 2.5))),
                Leaf("75%", () => Mutate(c => c.UiScale = 0.75)),
                Leaf("100%", () => Mutate(c => c.UiScale = 1)),
                Leaf("125%", () => Mutate(c => c.UiScale = 1.25)),
                Leaf("150%", () => Mutate(c => c.UiScale = 1.5))),
            Sub("Dimensione widget",
                Leaf("Piccolo", () => SetWindowSize(width: 240)),
                Leaf("Medio", () => SetWindowSize(width: 360)),
                Leaf("Grande", () => SetWindowSize(width: 480)),
                Leaf("Adatta altezza", FitHeightNow)));

        var colors = Sub("Colori dei misuratori",
            ColorPicker("cpu", "CPU"), ColorPicker("gpu", "GPU"), ColorPicker("ram", "RAM"),
            ColorPicker("disk", "Disco"), ColorPicker("net", "Rete"), ColorPicker("ds", "DeepSeek"));

        var monitorMenu = Sub("Sposta sul monitor");
        var screens = WF.Screen.AllScreens;
        for (int i = 0; i < screens.Length; i++)
        {
            var mi = Choose($"Monitor {i + 1} · {screens[i].Bounds.Width}×{screens[i].Bounds.Height}" +
                            (screens[i].Primary ? "  (principale)" : ""),
                _hwnd != IntPtr.Zero && WF.Screen.FromHandle(_hwnd).DeviceName == screens[i].DeviceName, () => { });
            string device = screens[i].DeviceName;
            mi.Click += (_, _) => MoveToMonitor(device);
            monitorMenu.Items.Add(mi);
        }

        var position = Sub("Posizione",
            monitorMenu,
            Toggle("Sempre in primo piano", _config.Topmost, v => Mutate(c => c.Topmost = v, false)),
            Toggle("Tieni sul desktop (Win+D)", _config.KeepOnDesktop, v => { SetKeepOnDesktop(v); }),
            Toggle("Blocca posizione e dimensioni", _config.Locked, v => Mutate(c => c.Locked = v, false)),
            Toggle("HUD: clic attraverso (Ctrl+Alt+H)", _config.ClickThrough, _ => ToggleClickThrough()),
            Leaf("Reimposta posizione", ResetPosition));

        var update = Sub("Aggiornamento",
            Choose("0,5 secondi", Math.Abs(_config.IntervalSeconds - 0.5) < 0.01, () => Mutate(c => c.IntervalSeconds = 0.5)),
            Choose("1 secondo", Math.Abs(_config.IntervalSeconds - 1) < 0.01, () => Mutate(c => c.IntervalSeconds = 1)),
            Choose("2 secondi", Math.Abs(_config.IntervalSeconds - 2) < 0.01, () => Mutate(c => c.IntervalSeconds = 2)));

        var newMenu = Sub("Nuovo widget");
        foreach (var preset in WidgetPresets.All)
        {
            string? key = preset.Key;
            newMenu.Items.Add(Leaf(preset.Label, () => _app.NewWidget(key)));
        }

        var system = Sub("Sistema",
            Toggle("Avvia con Windows", _app.StartupEnabled, v => _app.SetStartup(v)),
            newMenu,
            Leaf("Hub di controllo…", () => _app.ShowHub()),
            Toggle("Rendering CPU (se compare l'overlay NVIDIA)", _config.SoftwareRender,
                v => { _config.SoftwareRender = v; _app.ApplyRenderMode(v); _app.Settings.Save(_config); }),
            new Separator(),
            Leaf("Chiudi questo widget", RequestClose),
            Leaf("Esci da HW Widget", () => _app.ExitAll()));

        var menu = new ContextMenu { FontSize = 12.5 };
        menu.Items.Add(content);
        menu.Items.Add(layout);
        menu.Items.Add(graphs);
        menu.Items.Add(appearance);
        menu.Items.Add(colors);
        menu.Items.Add(position);
        menu.Items.Add(update);
        menu.Items.Add(system);
        return menu;
    }

    private void ApplyMenuPreset(string key)
    {
        var preset = WidgetPresets.Find(key);
        if (preset == null) return;
        foreach (var element in WidgetConfig.ElementKeys)
            _config.SetElementVisible(element, preset.Elements.Contains(element, StringComparer.Ordinal));
        if (preset.Key is "ai" or "ds") _config.Layout = WidgetLayout.PanelGraph;
        ApplyConfig();
    }

    private MenuItem ColorPicker(string element, string label)
    {
        var root = new MenuItem { Header = Loc.T(label) };
        root.Items.Add(SwatchRow(element, "Automatico (per soglia)", "auto"));
        foreach (var (name, hex) in Palette.SwatchList)
            root.Items.Add(SwatchRow(element, name, hex));
        return root;
    }

    private MenuItem SwatchRow(string element, string name, string hex)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new Border
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = hex == "auto" ? ColorUtil.Brush(_palette.TextDim) : ColorUtil.Brush(ColorUtil.FromHex(hex, _palette.Text)),
        });
        header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
        var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = _config.ColorOf(element) == hex };
        mi.Click += (_, _) => Mutate(c => c.Colors[element] = hex);
        return mi;
    }

    // ------------------------------------------------------------------ cleanup

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_closing) return;
        try { SavePosition(); } catch { }
        _closing = true;
        _saveTimer.Stop();
        _resizeTimer.Stop();
        _desktopWatch.Stop();
        _app.UpdateDetailDemand(_config.Id, DetailKind.None);
        if (_view != null)
        {
            _view.RefreshRequested -= OnRefreshRequested;
            _view.DetailDemandChanged -= OnDetailDemandChanged;
            try { _view.Dispose(); } catch { }
            _view = null;
        }
        _source?.RemoveHook(WndProc);
        _app.OnWindowClosed(this);
    }
}
