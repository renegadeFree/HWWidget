using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Markup;
using HWWidgetNext.Models;
using HWWidgetNext.Security;
using HWWidgetNext.Services;

namespace HWWidgetNext.Ui;

/// <summary>
/// Finestra di aggiornamento per il solo canale firmato: download con verifica SHA-256,
/// annullamento reale, avvio diretto dell'installer verificato. Nessun aggiornamento silenzioso.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "Window WPF: il CancellationTokenSource viene annullato e liberato in Closed.")]
public sealed class UpdateWindow : Window
{
    private readonly AppController _app;
    private readonly UpdateInfo _info;
    private readonly ProgressBar _bar = new() { Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 14, 0, 8), Foreground = ColorUtil.Brush(Color.FromRgb(0x4C, 0xC2, 0xFF)), Background = ColorUtil.Brush(Color.FromArgb(0x2E, 255, 255, 255)) };
    private readonly TextBlock _status = new() { FontSize = 11.5, Foreground = ColorUtil.Brush(Color.FromArgb(0xCC, 255, 255, 255)), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _headline = new() { FontSize = 20, FontWeight = FontWeights.SemiBold };
    private readonly Button _action = new();
    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _completed;
    private bool _retry;

    private UpdateWindow(AppController app, UpdateInfo info)
    {
        _app = app;
        _info = info;
        Title = $"Aggiornamento HW Widget Next {info.Tag}";
        Width = 480;
        Height = 270;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AllowsTransparency = false;
        Background = ColorUtil.Brush(Color.FromArgb(0x01, 0x12, 0x12, 0x16));
        Foreground = ColorUtil.Brush(Colors.White);
        FontFamily = Fx.UiFont;
        FontSize = 12.5;
        Resources.Add(typeof(Button), (Style)XamlReader.Parse("""
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
  <Setter Property="Cursor" Value="Hand" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="Button">
        <Border x:Name="Bd" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
          <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.88" /></Trigger>
          <Trigger Property="IsPressed" Value="True"><Setter TargetName="Bd" Property="Opacity" Value="0.72" /></Trigger>
          <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Bd" Property="Opacity" Value="0.40" /></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
"""));
        Resources.Add(typeof(ProgressBar), (Style)XamlReader.Parse("""
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ProgressBar">
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="ProgressBar">
        <Grid x:Name="TemplateRoot" Height="6">
          <Border x:Name="PART_Track" Background="{TemplateBinding Background}" CornerRadius="3" />
          <Border x:Name="PART_Indicator" HorizontalAlignment="Left" Background="{TemplateBinding Foreground}" CornerRadius="3" />
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
"""));
        var icon = AppIcon.Wpf();
        if (icon != null) Icon = icon;
        Content = Build();
        Loaded += async (_, _) => await StartDownloadAsync();
        Closed += (_, _) => { try { _cts?.Cancel(); _cts?.Dispose(); } catch { } };
    }

    public static void PromptAndInstall(AppController app, UpdateInfo info)
    {
        string notes = string.IsNullOrWhiteSpace(info.Notes) ? "" : "\n\n" + info.Notes.Trim();
        if (notes.Length > 900) notes = notes[..900] + "…";
        var answer = MessageBox.Show(
            $"Nuova versione {info.Tag} disponibile.\n\n" +
            $"Dimensione installer: {info.Size / 1048576.0:0.0} MB\n" +
            $"Pubblicata: {info.PublishedAt.ToLocalTime():yyyy-MM-dd HH:mm}\n" +
            "Firma e integrità: verificate prima dell'esecuzione." + notes +
            "\n\nScaricare e installare adesso? HW Widget Next verrà chiuso e riaperto.",
            "Aggiornamento HW Widget Next", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        new UpdateWindow(app, info).Show();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        Backdrop.Apply(hwnd, BackdropKind.Blur, Palette.Dark);
    }

    private Border Build()
    {
        var root = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = ColorUtil.Brush(Color.FromArgb(0xCC, 0x1E, 0x1E, 0x22)),
            BorderBrush = ColorUtil.Brush(Color.FromArgb(0x22, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(26, 20, 26, 20),
        };
        var panel = new StackPanel();
        _headline.Text = $"HW Widget Next {_info.Tag}";
        panel.Children.Add(_headline);
        panel.Children.Add(new TextBlock
        {
            Text = "Aggiornamento firmato: il manifest è verificato con la chiave pubblica incorporata; " +
                   "l'installer viene scaricato via HTTPS e controllato con SHA-256 prima dell'avvio.",
            FontSize = 11.5,
            Foreground = ColorUtil.Brush(Color.FromArgb(0xC0, 255, 255, 255)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });
        panel.Children.Add(_bar);
        panel.Children.Add(_status);
        _status.Text = "Preparazione del download…";
        _action.Content = Loc.T("Annulla");
        _action.Padding = new Thickness(14, 6, 14, 6);
        _action.Margin = new Thickness(0, 14, 0, 0);
        _action.HorizontalAlignment = HorizontalAlignment.Right;
        _action.FontFamily = Fx.UiFont;
        _action.FontSize = 12.5;
        _action.Foreground = ColorUtil.Brush(Color.FromArgb(0xEF, 255, 255, 255));
        _action.Background = ColorUtil.Brush(Color.FromArgb(0x1A, 255, 255, 255));
        _action.BorderBrush = ColorUtil.Brush(Color.FromArgb(0x33, 255, 255, 255));
        _action.BorderThickness = new Thickness(1);
        _action.Click += async (_, _) =>
        {
            if (_busy) { _cts?.Cancel(); return; }
            if (_retry) { _retry = false; await StartDownloadAsync(); return; }
            if (_completed) { Close(); return; }
            await StartDownloadAsync();
        };
        panel.Children.Add(_action);
        root.Child = panel;
        root.MouseLeftButtonDown += (_, e) =>
        {
            if (e.LeftButton == MouseButtonState.Pressed) { try { DragMove(); } catch { } }
        };
        return root;
    }

    private async Task StartDownloadAsync()
    {
        if (_busy) return;
        _busy = true;
        _completed = false;
        _retry = false;
        _bar.Value = 0;
        _bar.Visibility = Visibility.Visible;
        _status.Text = "Download in corso…";
        _action.Content = Loc.T("Annulla");
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        try
        {
            double last = -1;
            long lastTicks = 0;
            var progress = new Progress<double>(p =>
            {
                long now = Environment.TickCount64;
                if (now - lastTicks < 80 && p < 1 && p > last) return;
                lastTicks = now;
                last = p;
                _bar.Value = Math.Clamp(p, 0, 1);
                _status.Text = $"Download in corso… {p:P0}";
            });
            string path = await _app.Update.DownloadAsync(_info, progress, _cts.Token);
            _completed = true;
            _bar.Value = 1;
            _status.Text = "Download verificato (SHA-256). Avvio dell'installer…";
            _action.Visibility = Visibility.Collapsed;
            await Task.Delay(350);
            _app.Update.LaunchInstaller(path, Environment.ProcessId);
            _app.ExitAll();
        }
        catch (OperationCanceledException)
        {
            _busy = false;
            _completed = true;
            _status.Text = "Download annullato. Nessun file è stato eseguito.";
            _bar.Visibility = Visibility.Collapsed;
            _action.Content = Loc.T("Chiudi");
        }
        catch (Exception ex)
        {
            _busy = false;
            _completed = true;
            _retry = true;
            _status.Text = "Aggiornamento non riuscito: " + ex.Message;
            _bar.Visibility = Visibility.Collapsed;
            _action.Content = "Riprova";
        }
        _busy = false;
    }
}
