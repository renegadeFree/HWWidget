using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using HWWidgetNext.Services;

namespace HWWidgetNext.Ui.WidgetParts;

/// <summary>Piccoli helper condivisi dai widget: pulsanti icona accessibili, barre, overlay tema.</summary>
internal static class WidgetUi
{
    private static readonly Lazy<ControlTemplate> IconTemplate = new(static () =>
        (ControlTemplate)XamlReader.Parse("""
<ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                 TargetType="{x:Type Button}">
  <Border x:Name="Bd" Background="{TemplateBinding Background}"
          BorderBrush="{TemplateBinding BorderBrush}"
          BorderThickness="{TemplateBinding BorderThickness}"
          CornerRadius="{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}"
          SnapsToDevicePixels="True">
    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
  </Border>
</ControlTemplate>
"""));

    private static Style? _scrollDark;
    private static Style? _scrollLight;
    private static readonly object ScrollGate = new();

    public static Color Accent(Palette p) => p.IsLight
        ? Color.FromRgb(0x0A, 0x84, 0xFF)
        : Color.FromRgb(0x4C, 0xC2, 0xFF);

    public static Color OverlayColor(Palette p, byte alpha) =>
        p.IsLight
            ? Color.FromArgb(alpha, 0x00, 0x00, 0x00)
            : Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF);

    public static SolidColorBrush Overlay(Palette p, byte alpha) => ColorUtil.Brush(OverlayColor(p, alpha));

    public static SolidColorBrush Tint(Color c, byte alpha) =>
        ColorUtil.Brush(Color.FromArgb(alpha, c.R, c.G, c.B));

    public static Brush Brush(Palette p, Color color) => ColorUtil.Brush(color);

    public static void SetText(TextBlock target, string text)
    {
        if (!string.Equals(target.Text, text, StringComparison.Ordinal))
            target.Text = text;
    }

    public static void SetVisible(UIElement element, bool visible)
    {
        Visibility wanted = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != wanted) element.Visibility = wanted;
    }

    public static void SetBrush(DependencyObject target, DependencyProperty property, Brush brush)
    {
        if (!ReferenceEquals(target.GetValue(property), brush))
            target.SetValue(property, brush);
    }

    public static string ElementName(string element) => element switch
    {
        "net" => "NET",
        "cpu" => "CPU",
        "gpu" => "GPU",
        "disk" => "DISCO",
        "ai" => "AI",
        "ds" => "DEEPSEEK",
        _ => "RAM",
    };

    /// <summary>Pulsante icona con template minimale, hover/focus/pressed visibili e nome UIA.</summary>
    public static Button IconButton(Palette p, string glyph, double fontSize, double radius,
        double padX, double padY, string tooltip, string automationName)
    {
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.TemplateProperty, IconTemplate.Value));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, ColorUtil.Brush(p.TextDim)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(padX, padY, padX, padY)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Overlay(p, 0x24)));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, ColorUtil.Brush(p.Text)));
        style.Triggers.Add(hover);

        var pressed = new Trigger { Property = ButtonBase.IsPressedProperty, Value = true };
        pressed.Setters.Add(new Setter(Control.BackgroundProperty, Overlay(p, 0x1A)));
        style.Triggers.Add(pressed);

        var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Control.BorderBrushProperty, ColorUtil.Brush(Accent(p))));
        focused.Setters.Add(new Setter(Control.BackgroundProperty, Overlay(p, 0x1A)));
        style.Triggers.Add(focused);

        var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
        style.Triggers.Add(disabled);

        var button = new Button
        {
            Content = new TextBlock
            {
                Text = glyph,
                FontFamily = Fx.IconFont,
                FontSize = Math.Max(1, fontSize),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            Tag = new CornerRadius(radius),
            Style = style,
            Focusable = true,
            IsTabStop = true,
            ToolTip = Loc.T(tooltip),
        };
        System.Windows.Automation.AutomationProperties.SetName(button, Loc.T(automationName));
        return button;
    }

    public static Style ScrollbarStyle(Palette p)
    {
        lock (ScrollGate)
        {
            if (p.IsLight && _scrollLight != null) return _scrollLight;
            if (!p.IsLight && _scrollDark != null) return _scrollDark;
            string thumb = p.IsLight ? "#59000000" : "#73FFFFFF";
            string xaml = $"""
<Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
       xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ScrollBar">
  <Setter Property="Width" Value="8" />
  <Setter Property="Background" Value="Transparent" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="ScrollBar">
        <Grid Background="Transparent">
          <Track x:Name="PART_Track" IsDirectionReversed="True">
            <Track.DecreaseRepeatButton>
              <RepeatButton Command="ScrollBar.PageUpCommand" Opacity="0" Focusable="False" />
            </Track.DecreaseRepeatButton>
            <Track.Thumb>
              <Thumb>
                <Thumb.Template>
                  <ControlTemplate TargetType="Thumb">
                    <Border Width="5" CornerRadius="2.5" Background="{thumb}" Margin="1.5,0,1.5,0" />
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
            <Track.IncreaseRepeatButton>
              <RepeatButton Command="ScrollBar.PageDownCommand" Opacity="0" Focusable="False" />
            </Track.IncreaseRepeatButton>
          </Track>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
""";
            var style = (Style)XamlReader.Parse(xaml);
            if (p.IsLight) _scrollLight = style; else _scrollDark = style;
            return style;
        }
    }
}

/// <summary>Riempimento proporzionale che si aggiorna anche quando cambia la larghezza dell'host.</summary>
internal sealed class FillBar
{
    private readonly Grid _host;
    private readonly Border _fill;
    private readonly double _fallback;
    private double _fraction;
    private double _minWidth;
    private bool _lastSet;

    public FillBar(Grid host, Border fill, double fallbackWidth)
    {
        _host = host;
        _fill = fill;
        _fallback = Math.Max(1, fallbackWidth);
        _host.SizeChanged += (_, e) => Apply(e.NewSize.Width);
    }

    public void SetFraction(double fraction, double minWidth = 0)
    {
        double f = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        if (_lastSet && Math.Abs(f - _fraction) < 0.0001 && Math.Abs(minWidth - _minWidth) < 0.0001) return;
        _fraction = f;
        _minWidth = minWidth;
        _lastSet = true;
        Apply(_host.ActualWidth);
    }

    private void Apply(double hostWidth)
    {
        if (!_lastSet) return;
        double w = hostWidth > 2 ? hostWidth : _fallback;
        double fill = _fraction * w;
        if (_minWidth > 0 && _fraction > 0) fill = Math.Max(_minWidth, fill);
        _fill.Width = Math.Max(0, fill);
    }
}
