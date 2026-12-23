using System;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using SD = System.Drawing;
using WF = System.Windows.Forms;

namespace HWWidgetNext.Ui;

/// <summary>Icona di notifica: clic sinistro mostra/nascondi, doppio clic apre l'Hub,
/// tasto destro apre il menu contestuale del tema corrente.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly AppController _app;
    private readonly WF.NotifyIcon _notify;
    private readonly DispatcherTimer _clickTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private SD.Icon? _fallbackIcon;
    private bool _disposed;

    public TrayIcon(AppController app)
    {
        _app = app;
        var icon = AppIcon.Drawing();
        if (icon == null) { _fallbackIcon = BuildFallback(); icon = _fallbackIcon; }
        _notify = new WF.NotifyIcon
        {
            Icon = icon,
            Text = "HW Widget Next",
            Visible = true,
        };
        _notify.MouseUp += (_, e) =>
        {
            if (e.Button == WF.MouseButtons.Right) ShowMenu();
        };
        _notify.MouseClick += (_, e) =>
        {
            if (e.Button != WF.MouseButtons.Left) return;
            _clickTimer.Stop();
            _clickTimer.Start();
        };
        _clickTimer.Tick += (_, _) =>
        {
            _clickTimer.Stop();
            _app.ToggleAllVisible();
        };
        _notify.DoubleClick += (_, _) =>
        {
            _clickTimer.Stop();
            _app.ShowHub();
        };
    }

    private SD.Icon BuildFallback()
    {
        using var bmp = new SD.Bitmap(32, 32);
        using (var g = SD.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(SD.Color.Transparent);
            using var bg = new SD.SolidBrush(SD.Color.FromArgb(235, 30, 30, 34));
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var a = new SD.SolidBrush(SD.Color.FromArgb(255, 76, 194, 255));
            using var bb = new SD.SolidBrush(SD.Color.FromArgb(255, 255, 184, 77));
            using var c = new SD.SolidBrush(SD.Color.FromArgb(255, 79, 209, 197));
            g.FillRectangle(a, 8, 17, 5, 8);
            g.FillRectangle(bb, 14, 11, 5, 14);
            g.FillRectangle(c, 20, 14, 5, 11);
        }
        return SD.Icon.FromHandle(bmp.GetHicon());
    }

    public void UpdateToolTip()
    {
        if (_disposed) return;
        try { _notify.Text = _app.AnyHud ? "HW Widget Next — HUD attivo (Ctrl+Alt+H)" : "HW Widget Next"; } catch { }
    }

    private void ShowMenu()
    {
        if (_disposed) return;
        var theme = _app.Widgets.Count > 0 ? _app.Widgets[0].Config.Theme : _app.Settings.Load("main").Theme;
        var menu = new ContextMenu
        {
            Resources = MenuStyles.Create(Palette.For(theme)),
            FontSize = 12.5,
            Placement = PlacementMode.MousePoint,
        };

        MenuItem Leaf(string text, Action action)
        {
            var mi = new MenuItem { Header = Loc.T(text) };
            mi.Click += (_, _) => action();
            return mi;
        }

        var newMenu = new MenuItem { Header = Loc.T("Nuovo widget") };
        foreach (var preset in WidgetPresets.All)
        {
            string? key = preset.Key;
            newMenu.Items.Add(Leaf(preset.Label, () => _app.NewWidget(key)));
        }

        menu.Items.Add(Leaf("Mostra / nascondi widget", _app.ToggleAllVisible));
        var hud = new MenuItem { Header = Loc.T("Clic attraverso (HUD)"), IsCheckable = true, IsChecked = _app.AnyHud };
        hud.Click += (_, _) => _app.SetHudAll(hud.IsChecked);
        menu.Items.Add(hud);
        menu.Items.Add(Leaf("Hub di controllo…", _app.ShowHub));
        menu.Items.Add(newMenu);
        var startup = new MenuItem { Header = Loc.T("Avvia con Windows"), IsCheckable = true, IsChecked = _app.StartupEnabled };
        startup.Click += (_, _) => _app.SetStartup(startup.IsChecked);
        menu.Items.Add(startup);
        menu.Items.Add(new Separator());
        menu.Items.Add(Leaf("Esci da HW Widget", _app.ExitAll));
        menu.IsOpen = true;
    }

    public void WarnHud()
    {
        if (_disposed) return;
        try
        {
            _notify.BalloonTipTitle = "Modalità HUD attiva";
            _notify.BalloonTipText = _app.HotkeyOk
                ? "Il widget non riceve più i clic. Premi Ctrl+Alt+H oppure usa il menu dell'icona nel tray per disattivarla."
                : "Il widget non riceve più i clic. Usa il menu dell'icona HW Widget Next nel tray per disattivarla.";
            _notify.ShowBalloonTip(6000);
        }
        catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _clickTimer.Stop();
        _notify.Visible = false;
        _notify.Dispose();
        _fallbackIcon?.Dispose();
    }
}
