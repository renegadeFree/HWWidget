using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using WF = System.Windows.Forms;
using Brush = System.Windows.Media.Brush;

namespace HWWidgetNext.Ui;

/// <summary>
/// Hub di controllo: finestra unica in stile Impostazioni di Windows con sidebar,
/// pagina "Aggiungi widget", una pagina per ogni widget vivo e "Impostazioni app".
/// Nessun timer: l'elenco si aggiorna sugli eventi di <see cref="AppController"/>
/// (iscrizione rimossa in OnClosed). Le modifiche live vengono applicate al widget
/// senza ricostruire la pagina; si ricostruisce solo per navigazione, aggiunta/chiusura
/// di widget, cambio lingua e modifiche esterne.
/// </summary>
public partial class ControlHub : Window
{
    internal const string PageAdd = "add";
    internal const string PageApp = "app";
    internal const string WidgetPrefix = "widget:";

    public const double DefaultWindowWidth = 980;
    public const double DefaultWindowHeight = 720;
    public const double MinimumWindowWidth = 760;
    public const double MinimumWindowHeight = 480;
    public const double SidebarWidth = 226;
    public const double TitleBarHeight = 44;

    private const int WM_GETMINMAXINFO = 0x0024;

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public MinMaxPoint Reserved;
        public MinMaxPoint MaxSize;
        public MinMaxPoint MaxPosition;
        public MinMaxPoint MinTrackSize;
        public MinMaxPoint MaxTrackSize;
    }

    private readonly AppController _app;
    private readonly Palette _palette = Palette.Dark;
    private readonly StackPanel _nav = new();
    private readonly StackPanel _content = new();
    private readonly List<string> _navKeys = new();
    private readonly Dictionary<string, NavRefs> _navRefs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _expanded = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _scrollByPage = new(StringComparer.Ordinal);

    private StackPanel _page = new();
    private Border? _rootBorder;
    private Border? _titleBarBorder;
    private Border? _navBorder;
    private ScrollViewer? _navScroll;
    private ScrollViewer? _contentScroll;
    private TextBlock? _pageTitle;
    private IntPtr _hwnd;
    private HwndSource? _source;
    private string _pageKey = PageAdd;
    private string? _pendingPageKey;
    private string? _focusAfterBuildId;
    private string? _lastError;
    private bool _closed;
    private bool _subscribed;
    private bool _rebuildQueued;
    private int _mutating;
    private int _localWidgetOps;
    private int _syncingSwitches;

    /// <summary>Chiave della pagina attiva: "add", "widget:&lt;id&gt;" oppure "app".</summary>
    public string ActivePageKey => _pageKey;

    /// <summary>Ultimo errore riportato da un'azione dell'Hub (diagnostica; vuoto se nessuno).</summary>
    public string LastError => _lastError ?? "";

    public ControlHub(AppController app)
    {
        _app = app ?? throw new ArgumentNullException(nameof(app));
        Title = Loc.T("Hub di controllo") + " — HW Widget Next";
        AutomationProperties.SetAutomationId(this, "control-hub");
        AutomationProperties.SetName(this, Title);

        double workW = SystemParameters.WorkArea.Width;
        double workH = SystemParameters.WorkArea.Height;
        bool hasWorkArea = workW >= 400 && workH >= 300;
        double w = hasWorkArea ? Math.Min(DefaultWindowWidth, Math.Max(480, workW - 40)) : DefaultWindowWidth;
        double h = hasWorkArea ? Math.Min(DefaultWindowHeight, Math.Max(360, workH - 40)) : DefaultWindowHeight;
        Width = w;
        Height = h;
        MinWidth = Math.Min(MinimumWindowWidth, w);
        MinHeight = Math.Min(MinimumWindowHeight, h);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = false;
        ShowInTaskbar = true;
        FontFamily = Fx.UiFont;
        FontSize = 12.5;
        // Sfondo quasi trasparente: il blur DWM scurisce il retro; il contenuto vero è nel Border radice.
        Background = new SolidColorBrush(Color.FromArgb(0x01, 0x12, 0x12, 0x16));
        Foreground = new SolidColorBrush(Colors.White);
        Resources = HubTheme.Create();
        var icon = AppIcon.Wpf();
        if (icon != null) Icon = icon;

        Content = BuildShell();

        _app.WidgetsChanged += OnWidgetsChanged;
        _app.AiUpdated += OnAiUpdated;
        _subscribed = true;
        Loaded += OnLoaded;
        Activated += OnActivated;
        StateChanged += OnStateChanged;

        Rebuild();
    }

    // ------------------------------------------------------------------ shell

    private Border BuildShell()
    {
        _rootBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = ColorUtil.Brush(Color.FromArgb(0x1A, 0x10, 0x10, 0x14)),
            BorderBrush = ColorUtil.Brush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = BuildBody(),
        };
        return _rootBorder;
    }

    private Grid BuildBody()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = BuildTitleBar();
        Grid.SetRow(titleBar, 0);
        grid.Children.Add(titleBar);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidebarWidth) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _navScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(10, 8, 6, 10),
            Content = _nav,
            Focusable = false,
            IsTabStop = false,
            CanContentScroll = false,
        };
        WithId(_navScroll, "hub-nav");
        AutomationProperties.SetName(_navScroll, Loc.T("Navigazione"));

        _navBorder = new Border
        {
            Background = ColorUtil.Brush(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF)),
            BorderBrush = ColorUtil.Brush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(0, 0, 1, 0),
            CornerRadius = new CornerRadius(0, 0, 0, 12),
            Child = _navScroll,
        };
        Grid.SetColumn(_navBorder, 0);
        body.Children.Add(_navBorder);

        _contentScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(26, 18, 26, 26),
            Content = _content,
            Focusable = false,
            IsTabStop = false,
            CanContentScroll = false,
            PanningMode = PanningMode.VerticalOnly,
        };
        WithId(_contentScroll, "hub-content");
        AutomationProperties.SetName(_contentScroll, Loc.T("Contenuto"));
        Grid.SetColumn(_contentScroll, 1);
        body.Children.Add(_contentScroll);

        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        return grid;
    }

    private Border BuildTitleBar()
    {
        var grid = new Grid { Height = TitleBarHeight, Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        left.Children.Add(new TextBlock
        {
            Text = "\uE945",
            FontFamily = Fx.IconFont,
            FontSize = 13,
            Foreground = Res("Accent"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        });
        var titleText = new TextBlock
        {
            Text = Loc.T("Hub di controllo"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Res("TextPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
        };
        WithId(titleText, "hub-title-text");
        left.Children.Add(titleText);
        Grid.SetColumn(left, 0);
        grid.Children.Add(left);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var minimize = new Button
        {
            Content = "\uE921",
            Style = (Style)Resources["HubTitleButton"],
            ToolTip = Loc.T("Riduci a icona"),
        };
        AutomationProperties.SetName(minimize, Loc.T("Riduci a icona"));
        AutomationProperties.SetHelpText(minimize, Loc.T("Riduci a icona"));
        WithId(minimize, "hub-minimize");
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        buttons.Children.Add(minimize);

        var close = new Button
        {
            Content = "\uE8BB",
            Style = (Style)Resources["HubTitleCloseButton"],
            ToolTip = Loc.T("Chiudi"),
        };
        AutomationProperties.SetName(close, Loc.T("Chiudi"));
        AutomationProperties.SetHelpText(close, Loc.T("Chiudi l'Hub di controllo"));
        WithId(close, "hub-close");
        close.Click += (_, _) => Close();
        buttons.Children.Add(close);

        Grid.SetColumn(buttons, 1);
        grid.Children.Add(buttons);

        grid.MouseLeftButtonDown += OnTitleBarMouseDown;

        _titleBarBorder = new Border
        {
            Height = TitleBarHeight,
            Background = ColorUtil.Brush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            CornerRadius = new CornerRadius(12, 12, 0, 0),
            Child = grid,
        };
        WithId(_titleBarBorder, "hub-titlebar");
        return _titleBarBorder;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is ButtonBase) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            e.Handled = true;
            return;
        }
        if (WindowState == WindowState.Maximized) return;
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        ApplyWindowChrome();
    }

    private void ApplyWindowChrome()
    {
        bool max = WindowState == WindowState.Maximized;
        var radius = max ? new CornerRadius(0) : new CornerRadius(12);
        if (_rootBorder != null)
        {
            _rootBorder.CornerRadius = radius;
            _rootBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
        }
        if (_titleBarBorder != null) _titleBarBorder.CornerRadius = new CornerRadius(radius.TopLeft, radius.TopRight, 0, 0);
        if (_navBorder != null) _navBorder.CornerRadius = new CornerRadius(0, 0, radius.BottomRight, radius.BottomLeft);
    }

    // ------------------------------------------------------------------ eventi finestra

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
        if (_source?.CompositionTarget != null) _source.CompositionTarget.BackgroundColor = Colors.Transparent;
        Backdrop.Apply(_hwnd, BackdropKind.Blur, _palette);
        ApplyWindowChrome();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hwnd != IntPtr.Zero) Backdrop.Apply(_hwnd, BackdropKind.Blur, _palette);
        ApplyWindowChrome();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_closed) return;
            if (Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this))
            {
                if (_navRefs.TryGetValue(_pageKey, out var active)) FocusElement(active.Button);
                else if (_navRefs.TryGetValue(PageAdd, out var add)) FocusElement(add.Button);
            }
        }));
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        // DWM può azzerare il blur quando la finestra viene riattivata: lo si riapplica.
        if (_hwnd != IntPtr.Zero) Backdrop.Apply(_hwnd, BackdropKind.Blur, _palette);
    }

    private void OnStateChanged(object? sender, EventArgs e) => ApplyWindowChrome();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        if (_subscribed)
        {
            _subscribed = false;
            _app.WidgetsChanged -= OnWidgetsChanged;
            _app.AiUpdated -= OnAiUpdated;
        }
        try { _source?.RemoveHook(WndProc); } catch { }
        _source = null;
        base.OnClosed(e);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_GETMINMAXINFO && lParam != IntPtr.Zero)
        {
            try
            {
                var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                var screen = WF.Screen.FromHandle(hwnd) ?? WF.Screen.PrimaryScreen;
                if (screen != null)
                {
                    var work = screen.WorkingArea;
                    var bounds = screen.Bounds;
                    // Massimizza dentro l'area di lavoro del monitor corrente: la taskbar resta visibile.
                    mmi.MaxPosition.X = work.Left - bounds.Left;
                    mmi.MaxPosition.Y = work.Top - bounds.Top;
                    mmi.MaxSize.X = work.Width;
                    mmi.MaxSize.Y = work.Height;
                    mmi.MaxTrackSize.X = Math.Max(mmi.MaxTrackSize.X, work.Width);
                    mmi.MaxTrackSize.Y = Math.Max(mmi.MaxTrackSize.Y, work.Height);
                    Marshal.StructureToPtr(mmi, lParam, true);
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ tastiera

    private static bool IsTextInput(DependencyObject? element) => element is TextBoxBase or PasswordBox;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            // Un menu a tendina aperto gestisce Esc da solo (lo chiude) e un campo di testo
            // lo usa per annullare: in quei casi non si chiude l'Hub.
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) { base.OnPreviewKeyDown(e); return; }
            if (IsTextInput(Keyboard.FocusedElement as DependencyObject)) { base.OnPreviewKeyDown(e); return; }
            e.Handled = true;
            Close();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    // ------------------------------------------------------------------ eventi controller

    private void OnWidgetsChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnWidgetsChanged));
            return;
        }
        // Le modifiche applicate dall'Hub stesso non devono ricostruire la pagina.
        if (_mutating > 0 || _localWidgetOps > 0) return;
        ScheduleRebuild();
    }

    private void ScheduleRebuild()
    {
        if (_closed || _rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _rebuildQueued = false;
            if (_closed || _mutating > 0 || _localWidgetOps > 0) return;
            Rebuild();
        }));
    }

    private void OnAiUpdated()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(OnAiUpdated));
            return;
        }
        _lastAiUpdatedUtc = DateTime.UtcNow;
        RefreshAiStatusLabel();
        // AppController azzera AiBusy nel finally, dopo aver accodato l'evento: si rivaluta a priorità bassa.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_closed) RefreshAiStatusLabel();
        }));
    }

    // ------------------------------------------------------------------ navigazione e rebuild

    private static string PageAutomationId(string pageKey)
    {
        if (pageKey == PageAdd) return "page-add";
        if (pageKey == PageApp) return "page-app";
        if (pageKey.StartsWith(WidgetPrefix, StringComparison.Ordinal)) return "page-widget-" + pageKey[WidgetPrefix.Length..];
        return "page";
    }

    private void NavigateTo(string pageKey)
    {
        if (_closed || string.Equals(pageKey, _pageKey, StringComparison.Ordinal)) return;
        Rebuild(pageKey);
    }

    private void Rebuild(string? requestedKey = null)
    {
        if (_closed) return;
        string? requested = requestedKey ?? _pendingPageKey;
        _pendingPageKey = null;
        string oldKey = _pageKey;
        double oldScroll = _contentScroll?.VerticalOffset ?? 0;
        double oldNavScroll = _navScroll?.VerticalOffset ?? 0;
        if (!string.IsNullOrEmpty(oldKey)) _scrollByPage[oldKey] = oldScroll;

        var widgets = _app.Widgets.ToList();
        var keys = new List<string>(widgets.Count + 2) { PageAdd };
        foreach (var w in widgets) keys.Add(WidgetPrefix + w.InstanceId);
        keys.Add(PageApp);

        string newKey;
        if (requested != null && keys.Contains(requested, StringComparer.Ordinal))
        {
            newKey = requested;
        }
        else if (keys.Contains(oldKey, StringComparer.Ordinal))
        {
            newKey = oldKey;
        }
        else if (oldKey.StartsWith(WidgetPrefix, StringComparison.Ordinal))
        {
            // Widget chiuso: si passa al vicino nella stessa posizione, oppure alle impostazioni.
            int oldIndex = _navKeys.IndexOf(oldKey);
            int oldWidgetIndex = Math.Max(0, oldIndex - 1);
            newKey = widgets.Count > 0
                ? WidgetPrefix + widgets[Math.Min(oldWidgetIndex, widgets.Count - 1)].InstanceId
                : PageApp;
        }
        else
        {
            newKey = PageAdd;
        }

        bool samePage = string.Equals(newKey, oldKey, StringComparison.Ordinal);
        ResetPageReferences();
        _pageKey = newKey;

        BuildNav(widgets, newKey);

        _content.Children.Clear();
        _page = new StackPanel();
        WithId(_page, PageAutomationId(newKey));
        _content.Children.Add(_page);

        if (newKey == PageAdd) BuildAddPage();
        else if (newKey == PageApp) BuildAppPage();
        else
        {
            var widget = widgets.FirstOrDefault(x => string.Equals(WidgetPrefix + x.InstanceId, newKey, StringComparison.Ordinal));
            if (widget != null) BuildWidgetPage(widget);
            else BuildAddPage();
        }

        Title = Loc.T("Hub di controllo") + " — HW Widget Next";
        Loc.Apply(this);

        double target = samePage
            ? oldScroll
            : (_scrollByPage.TryGetValue(newKey, out double saved) ? saved : 0);
        string? focusId = _focusAfterBuildId;
        _focusAfterBuildId = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_closed) return;
            RestoreScroll(_contentScroll, target);
            RestoreScroll(_navScroll, oldNavScroll);
            if (focusId != null) FocusElement(FindByAutomationId(_page, focusId));
        }));
    }

    private static void RestoreScroll(ScrollViewer? viewer, double offset)
    {
        if (viewer == null) return;
        try
        {
            viewer.UpdateLayout();
            double max = Math.Max(0, viewer.ScrollableHeight);
            viewer.ScrollToVerticalOffset(Math.Clamp(offset, 0, max));
        }
        catch { }
    }

    private void ResetPageReferences()
    {
        _pageTitle = null;
        ResetWidgetRefs();
        ResetAppRefs();
    }

    private void BuildNav(IReadOnlyList<WidgetWindow> widgets, string activeKey)
    {
        _nav.Children.Clear();
        _navRefs.Clear();
        _navKeys.Clear();

        AddNavItem(PageAdd, "\uE710", Loc.T("Aggiungi widget"), Loc.T("Nuovi pannelli"), "nav-add", activeKey);

        _nav.Children.Add(new TextBlock
        {
            Text = Loc.T("WIDGET"),
            FontSize = 10.5,
            Foreground = Res("TextSecondary"),
            Opacity = 0.8,
            Margin = new Thickness(10, 14, 0, 4),
        });
        foreach (var w in widgets)
        {
            string key = WidgetPrefix + w.InstanceId;
            string title = Loc.T(w.Config.DisplayName);
            string subtitle = Loc.T(HubOptions.LayoutLabel(w.Config.Layout));
            AddNavItem(key, "\uE9D9", title, subtitle, "nav-widget-" + w.InstanceId, activeKey);
        }

        _nav.Children.Add(new TextBlock
        {
            Text = Loc.T("APPLICAZIONE"),
            FontSize = 10.5,
            Foreground = Res("TextSecondary"),
            Opacity = 0.8,
            Margin = new Thickness(10, 14, 0, 4),
        });
        AddNavItem(PageApp, "\uE713", Loc.T("Impostazioni app"), Loc.T("Avvio, tray, uscita"), "nav-app", activeKey);
    }

    private void AddNavItem(string key, string glyph, string title, string subtitle, string automationId, string activeKey)
    {
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = Fx.IconFont,
            FontSize = 14,
            Width = 24,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("TextSecondary"),
        };
        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            Foreground = Res("TextPrimary"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var subtitleText = new TextBlock
        {
            Text = subtitle,
            FontSize = 10.5,
            Opacity = 0.6,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var texts = new StackPanel();
        texts.Children.Add(titleText);
        texts.Children.Add(subtitleText);
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        stack.Children.Add(icon);
        stack.Children.Add(texts);

        bool active = string.Equals(key, activeKey, StringComparison.Ordinal);
        var button = new Button
        {
            Content = stack,
            Style = (Style)Resources["HubNavButton"],
            Tag = active ? "active" : null,
        };
        WithId(button, automationId);
        AutomationProperties.SetName(button, title);
        AutomationProperties.SetHelpText(button, subtitle);
        AutomationProperties.SetItemStatus(button, active ? Loc.T("Pagina attiva") : "");
        button.Click += (_, _) => NavigateTo(key);

        _nav.Children.Add(button);
        _navRefs[key] = new NavRefs(button, titleText, subtitleText);
        _navKeys.Add(key);
    }

    /// <summary>Esegue una modifica live sul widget: l'evento WidgetsChanged conseguente non ricostruisce l'Hub.</summary>
    private void ApplyWidgetLive(WidgetWindow w)
    {
        _mutating++;
        try
        {
            w.ApplyConfig();
        }
        catch (Exception ex)
        {
            ReportError(Loc.T("Impossibile applicare la modifica al widget"), ex);
        }
        finally
        {
            _mutating--;
        }
        UpdateDynamicWidgetLabels(w);
        SyncElementSwitches();
    }

    private void UpdateDynamicWidgetLabels(WidgetWindow w)
    {
        string key = WidgetPrefix + w.InstanceId;
        string display = Loc.T(w.Config.DisplayName);
        if (string.Equals(_pageKey, key, StringComparison.Ordinal) && _pageTitle != null)
            _pageTitle.Text = $"Widget \u201C{display}\u201D";
        if (_navRefs.TryGetValue(key, out var nav))
        {
            nav.Title.Text = display;
            nav.Subtitle.Text = Loc.T(HubOptions.LayoutLabel(w.Config.Layout));
            AutomationProperties.SetName(nav.Button, display);
            AutomationProperties.SetHelpText(nav.Button, nav.Subtitle.Text);
        }
    }

    /// <summary>Esegue un'operazione che può aggiungere/chiudere widget senza doppie ricostruzioni.</summary>
    private void RunWidgetOperation(Action operation)
    {
        _localWidgetOps++;
        try
        {
            operation();
        }
        catch (Exception ex)
        {
            ReportError(Loc.T("Operazione sui widget non riuscita"), ex);
        }
        finally
        {
            _localWidgetOps--;
        }
    }
}
