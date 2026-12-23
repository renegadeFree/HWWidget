using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HWWidgetNext.Infrastructure;
using HWWidgetNext.Models;
using HWWidgetNext.Security;
using HWWidgetNext.Services;
using HWWidgetNext.Services.Sensors;
using MessageBox = System.Windows.MessageBox;
using Application = System.Windows.Application;

namespace HWWidgetNext.Ui;

/// <summary>Proprietario di tray, hotkey, widget, hub, sampler e servizi applicativi.</summary>
public sealed class AppController : IDisposable
{
    public static AppController? Current { get; private set; }

    public AppPaths Paths { get; }
    public SettingsStore Settings { get; }
    public PreferencesStore Preferences { get; }
    public SecretStore Secrets { get; }
    public StartupService Startup { get; }
    public SensorService Sensors { get; }
    public AiService Ai { get; }
    public UpdateService Update { get; }

    private readonly List<WidgetWindow> _windows = new();
    private readonly Dictionary<string, DetailKind> _detailByWidget = new(StringComparer.Ordinal);
    private TrayIcon? _tray;
    private HwndSource? _hotkeySink;
    private ControlHub? _hub;
    private readonly DispatcherTimer _aiTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private DateTime _aiLast = DateTime.MinValue;
    private int _aiBusy;
    private bool _exiting;
    private bool _disposed;

    public event Action? WidgetsChanged;
    public event Action? AiUpdated;

    public bool Exiting => _exiting;
    public IReadOnlyList<WidgetWindow> Widgets => _windows;
    public bool HotkeyOk { get; private set; }
    public string HotkeyText { get; private set; } = "";
    public bool AnyHud => _windows.Any(w => w.Config.ClickThrough);

    public AppController(AppPaths paths)
    {
        Current = this;
        Paths = paths;
        Settings = new SettingsStore(paths);
        Preferences = new PreferencesStore(paths);
        Secrets = new SecretStore(paths);
        Startup = new StartupService();
        Sensors = new SensorService();
        Ai = new AiService(Secrets);
        Update = new UpdateService(paths);
    }

    public void Start()
    {
        Loc.Initialize(Paths);
        ApplyRenderMode();
        Sensors.SnapshotUpdated += OnSensorSnapshot;
        Sensors.Start();

        var ids = Settings.OpenIds().ToList();
        if (ids.Count == 0)
        {
            // Come la versione classica: senza widget aperti si riparte dal principale.
            ids.Add("main");
            var mainCfg = Settings.Load("main");
            mainCfg.Closed = false;
            Settings.Save(mainCfg);
        }
        foreach (var id in ids) OpenWindow(Settings.Load(id));

        _tray = new TrayIcon(this);
        RegisterHotkey();
        _aiTimer.Tick += (_, _) => MaybePeriodicAiRefresh();
        _aiTimer.Start();
        SyncSampling();
        MaybeRefreshAi(forceInitial: true);
        CheckUpdatesOnStartup();
    }

    // ------------------------------------------------------------------ windows

    private void OpenWindow(WidgetConfig config)
    {
        var w = new WidgetWindow(this, config);
        w.CloseRequested += CloseWidget;
        _windows.Add(w);
        w.Show();
        SyncSampling();
        if (w.NeedsAi) MaybeRefreshAi(forceInitial: true);
        WidgetsChanged?.Invoke();
    }

    public void NewWidget(string? presetKey)
    {
        if (_windows.Count >= SettingsStore.MaxWidgets)
        {
            MessageBox.Show($"Limite di {SettingsStore.MaxWidgets} widget raggiunto.", AppPaths.ProductName,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var preset = WidgetPresets.Find(presetKey);
        var cfg = new WidgetConfig { Id = Settings.NewId(), Closed = false };
        if (preset != null) WidgetPresets.Apply(cfg, preset);
        else
        {
            cfg.Name = "TUTTO";
            cfg.Layout = WidgetLayout.Rows;
        }
        cfg.Sanitized();
        Settings.Save(cfg);
        OpenWindow(Settings.Load(cfg.Id));
    }

    public void ReopenWidget(string id)
    {
        if (!AppPaths.IsValidWidgetId(id) || _windows.Any(w => w.InstanceId == id)) return;
        var cfg = Settings.Load(id);
        cfg.Closed = false;
        Settings.Save(cfg);
        OpenWindow(cfg);
    }

    private void CloseWidget(WidgetWindow w)
    {
        if (!_windows.Contains(w)) return;
        w.Config.Closed = true;
        w.SavePosition();
        Settings.Save(w.Config);
        w.CloseRequested -= CloseWidget;
        w.Close();
    }

    public void CloseAllWidgets()
    {
        foreach (var w in _windows.ToList()) CloseWidget(w);
    }

    internal void OnWindowClosed(WidgetWindow w)
    {
        if (_windows.Remove(w))
        {
            _detailByWidget.Remove(w.InstanceId);
            UpdateSensorDetailMask();
            SyncSampling();
            WidgetsChanged?.Invoke();
        }
    }

    public void ToggleAllVisible()
    {
        bool anyVisible = _windows.Any(w => w.IsVisible);
        foreach (var w in _windows) w.SetVisible(!anyVisible);
        SyncSampling();
    }

    public void SetHudAll(bool on)
    {
        foreach (var w in _windows)
            if (w.Config.ClickThrough != on) w.SetClickThrough(on);
        if (on) _tray?.WarnHud();
        _tray?.UpdateToolTip();
        SyncSampling();
    }

    public void ToggleHudAll()
    {
        SetHudAll(!AnyHud);
    }

    public void NotifyClickThroughChanged()
    {
        _tray?.UpdateToolTip();
    }

    public void ExitAll()
    {
        if (_exiting) return;
        _exiting = true;
        _aiTimer.Stop();
        try { _hub?.Close(); } catch { }
        foreach (var w in _windows.ToList())
        {
            try { w.SavePosition(); } catch { }
            w.CloseRequested -= CloseWidget;
            try { w.Close(); } catch { }
        }
        _windows.Clear();
        Dispose();
        Application.Current?.Shutdown();
    }

    public void ShowHub()
    {
        if (_exiting) return;
        if (_hub is { IsLoaded: true })
        {
            _hub.Activate();
            return;
        }
        _hub = new ControlHub(this);
        _hub.Closed += (_, _) => _hub = null;
        _hub.Show();
        _hub.Activate();
    }

    internal void HubClosed() => _hub = null;

    // ------------------------------------------------------------------ sampling

    public void SyncSampling()
    {
        if (_exiting || _disposed) return;
        foreach (var w in _windows)
        {
            if (w.IsVisible) Sensors.SetInterval(w.InstanceId, w.IntervalSeconds);
            else Sensors.RemoveWidget(w.InstanceId);
        }
        UpdateSensorDetailMask();
    }

    private void UpdateSensorDetailMask()
    {
        DetailKind mask = DetailKind.None;
        foreach (var kind in _detailByWidget.Values) mask |= kind;
        Sensors.SetDetails(mask);
    }

    public void UpdateDetailDemand(string widgetId, DetailKind kind)
    {
        if (kind == DetailKind.None) _detailByWidget.Remove(widgetId);
        else _detailByWidget[widgetId] = kind;
        UpdateSensorDetailMask();
    }

    private void OnSensorSnapshot(SensorSnapshot snapshot)
    {
        if (_exiting || _disposed) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        try
        {
            dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                if (_exiting) return;
                foreach (var w in _windows.ToList()) w.DeliverSnapshot(snapshot);
            }));
        }
        catch { }
    }

    public void NotifyConfigChanged(WidgetWindow window)
    {
        if (window.NeedsAi) MaybeRefreshAi(forceInitial: false);
        WidgetsChanged?.Invoke();
    }

    // ------------------------------------------------------------------ AI

    private bool AnyWindowNeedsAi() => _windows.Any(w => w.NeedsAi);

    public void RefreshAi()
    {
        _ = RefreshAiAsync();
    }

    public async Task RefreshAiAsync()
    {
        if (Interlocked.CompareExchange(ref _aiBusy, 1, 0) != 0) return;
        try
        {
            var secrets = Secrets.Load();
            var snapshot = await Ai.FetchAsync(secrets).ConfigureAwait(false);
            _aiLast = DateTime.UtcNow;
            Sensors.UpdateAi(snapshot);
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
                try { await dispatcher.BeginInvoke(new Action(() => AiUpdated?.Invoke())); } catch { }
        }
        catch
        {
            // Un errore imprevisto non deve fermare il widget: il servizio AI riporta già
            // gli errori nel proprio Status; qui evitiamo solo eccezioni non gestite.
        }
        finally
        {
            Interlocked.Exchange(ref _aiBusy, 0);
        }
    }

    private void MaybePeriodicAiRefresh()
    {
        if (!AnyWindowNeedsAi()) return;
        var prefs = Preferences.Load();
        if ((DateTime.UtcNow - _aiLast).TotalMinutes >= Math.Max(1, prefs.RefreshMinutes))
            _ = RefreshAiAsync();
    }

    private void MaybeRefreshAi(bool forceInitial)
    {
        if (Volatile.Read(ref _aiBusy) != 0) return;
        if (!AnyWindowNeedsAi()) return;
        if (!forceInitial && _aiLast != DateTime.MinValue && (DateTime.UtcNow - _aiLast).TotalSeconds < 3) return;
        if ((DateTime.UtcNow - _aiLast).TotalSeconds < 2) return;
        _ = RefreshAiAsync();
    }

    public bool AiBusy => Volatile.Read(ref _aiBusy) != 0;

    // ------------------------------------------------------------------ rendering mode

    public void ApplyRenderMode(bool? software = null)
    {
        bool useSoftware = software ?? (_windows.Count > 0
            ? _windows[0].SoftwareRender
            : Settings.Load("main").SoftwareRender);
        RenderOptions.ProcessRenderMode = useSoftware ? RenderMode.SoftwareOnly : RenderMode.Default;
    }

    // ------------------------------------------------------------------ startup + hotkey

    public bool StartupEnabled => Startup.IsEnabled;

    public void SetStartup(bool enabled)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) throw new InvalidOperationException("Percorso dell'eseguibile non disponibile");
            Startup.Set(enabled, exe);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Impossibile modificare l'avvio automatico: " + ex.Message, AppPaths.ProductName,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RegisterHotkey()
    {
        try
        {
            var p = new HwndSourceParameters("HWWidgetNextHotkey") { Width = 0, Height = 0, WindowStyle = 0 };
            _hotkeySink = new HwndSource(p);
            _hotkeySink.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == 0x0312)
                {
                    ToggleHudAll();
                    handled = true;
                }
                return IntPtr.Zero;
            });
            HotkeyOk = Native.RegisterHotKey(_hotkeySink.Handle, 1, Native.MOD_CONTROL | Native.MOD_ALT, 0x48);
            HotkeyText = "Ctrl+Alt+H";
            if (!HotkeyOk)
            {
                HotkeyOk = Native.RegisterHotKey(_hotkeySink.Handle, 1, Native.MOD_CONTROL | Native.MOD_SHIFT, 0x48);
                HotkeyText = HotkeyOk ? "Ctrl+Shift+H" : Loc.T("non disponibile");
            }
        }
        catch
        {
            HotkeyOk = false;
            HotkeyText = Loc.T("non disponibile");
        }
    }

    // ------------------------------------------------------------------ updates (integrazione in UpdateWindow)

    private void CheckUpdatesOnStartup()
    {
        if (!Update.IsConfigured) return;
        if (!Preferences.Load().CheckUpdatesOnStartup) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(8000).ConfigureAwait(false);
                var result = await Update.CheckAsync().ConfigureAwait(false);
                if (!result.UpdateAvailable || result.Update == null) return;
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted) return;
                await dispatcher.BeginInvoke(new Action(() => UpdateWindow.PromptAndInstall(this, result.Update)));
            }
            catch { }
        });
    }

    public async Task CheckForUpdatesManualAsync(Window? owner = null)
    {
        if (!Update.IsConfigured)
        {
            MessageBox.Show(owner, "Canale aggiornamenti non configurato in questa build.\n\n" +
                "Per sicurezza gli aggiornamenti automatici sono disattivati finché non viene " +
                "incorporata una chiave pubblica di firma e un feed firmato.", AppPaths.ProductName,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            var result = await Update.CheckAsync().ConfigureAwait(true);
            if (!result.UpdateAvailable || result.Update == null)
            {
                MessageBox.Show(owner, result.Message.Length > 0 ? result.Message : "Nessun aggiornamento disponibile.",
                    AppPaths.ProductName, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            UpdateWindow.PromptAndInstall(this, result.Update);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "Controllo aggiornamenti non riuscito: " + ex.Message, AppPaths.ProductName,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ------------------------------------------------------------------ dispose

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _aiTimer.Stop(); } catch { }
        try { Sensors.SnapshotUpdated -= OnSensorSnapshot; } catch { }
        try { Sensors.Dispose(); } catch { }
        try { Ai.Dispose(); } catch { }
        try { Update.Dispose(); } catch { }
        if (_hotkeySink != null)
        {
            try { Native.UnregisterHotKey(_hotkeySink.Handle, 1); } catch { }
            try { _hotkeySink.Dispose(); } catch { }
            _hotkeySink = null;
        }
        try { _tray?.Dispose(); } catch { }
        _tray = null;
    }
}
