using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace HWWidgetNext.Setup;

internal sealed class SetupWindow : Window
{
    private readonly CheckBox _startup = new() { Content = "Avvia HW Widget Next con Windows", IsChecked = true };
    private readonly CheckBox _desktop = new() { Content = "Crea un collegamento sul desktop", IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Foreground = B("#B3FFFFFF"), FontSize = 12, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _install = Button("Installa", true);
    private readonly Button _launch = Button("Avvia HW Widget Next", false);
    private readonly Button _uninstall = Button("Disinstalla", false);

    private static SolidColorBrush B(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
    private static readonly FontFamily Ui = new("Segoe UI Variable Text, Segoe UI");

    private static Button Button(string text, bool accent)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(18, 8, 18, 8),
            Margin = new Thickness(0, 14, 8, 0),
            FontFamily = Ui,
            FontSize = 13,
            Foreground = B(accent ? "#FF003049" : "#FFEEEEF4"),
            Background = B(accent ? "#FF4CC2FF" : "#22FFFFFF"),
            BorderBrush = B(accent ? "#FF4CC2FF" : "#33FFFFFF"),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
        };
        return b;
    }

    public SetupWindow()
    {
        Title = "Installa HW Widget Next";
        Width = 560;
        Height = 500;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Ui;
        FontSize = 13;
        Background = B("#FF1E1E22");
        Foreground = B("#FFEEEEF4");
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
        Content = Build();
        RefreshState();
    }

    private StackPanel Build()
    {
        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        root.Children.Add(new TextBlock { Text = "HW Widget Next", FontSize = 27, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = "Widget di monitoraggio (CPU, GPU, RAM, disco, rete, AI) in stile acrylic/Mica per Windows 11.\n" +
                   "Installazione per l'utente corrente: non serve l'amministratore.",
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 14),
        });
        var card = new Border
        {
            Background = B("#2AFFFFFF"),
            BorderBrush = B("#22FFFFFF"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(16, 13, 16, 13),
        };
        var checks = new StackPanel();
        foreach (var cb in new[] { _startup, _desktop })
        {
            cb.FontFamily = Ui;
            cb.Foreground = B("#FFEEEEF4");
            cb.Margin = new Thickness(0, 4, 0, 4);
            checks.Children.Add(cb);
        }
        card.Child = checks;
        root.Children.Add(card);
        root.Children.Add(new TextBlock
        {
            Text = "La versione classica HW Widget non viene toccata. Dati e segreti del nuovo fork vivono in " + Installer.DataDir + ".",
            Opacity = 0.65,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
        });

        _install.Click += (_, _) => DoInstall();
        _launch.Click += (_, _) => Launch();
        _uninstall.Click += (_, _) => { Installer.Uninstall(interactive: true); RefreshState(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_install);
        buttons.Children.Add(_launch);
        buttons.Children.Add(_uninstall);
        root.Children.Add(buttons);
        root.Children.Add(_status);
        return root;
    }

    private void RefreshState()
    {
        bool installed = Installer.Installed;
        _uninstall.IsEnabled = installed;
        _launch.IsEnabled = installed;
        _status.Text = installed
            ? $"HW Widget Next risulta installato in:\n{Installer.TargetDir}"
            : "HW Widget Next non è installato su questo PC.\nIntegrità del payload: verificata all'installazione (SHA-256).";
    }

    private void DoInstall()
    {
        try
        {
            _install.IsEnabled = false;
            Installer.Install(_startup.IsChecked == true, _desktop.IsChecked == true, out string report);
            RefreshState();
            _status.Text += "\n\n" + report;
            var answer = MessageBox.Show(report + "\n\nAvviare HW Widget Next adesso?", "Installazione completata",
                MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (answer == MessageBoxResult.Yes) Launch();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Installazione non riuscita:\n" + ex.Message, "Errore", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { _install.IsEnabled = true; }
    }

    private static void Launch()
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = Installer.TargetExe, WorkingDirectory = Installer.TargetDir, UseShellExecute = true });
        }
        catch { }
    }
}
