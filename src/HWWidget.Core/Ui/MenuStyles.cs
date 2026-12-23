using System;
using System.Windows;
using System.Windows.Markup;

namespace HWWidgetNext.Ui;

/// <summary>Stile dei menu contestuali coerente con il widget (cache per tema).</summary>
public static class MenuStyles
{
    private static ResourceDictionary? _light, _dark;
    private static readonly object Gate = new();

    public static ResourceDictionary Create(Palette palette)
    {
        lock (Gate)
        {
            if (palette.IsLight && _light != null) return _light;
            if (!palette.IsLight && _dark != null) return _dark;
            var dict = Build(palette);
            if (palette.IsLight) _light = dict; else _dark = dict;
            return dict;
        }
    }

    private static ResourceDictionary Build(Palette p)
    {
        string bg = p.IsLight ? "#F2F7F7F7" : "#F22B2B2B";
        string hover = p.IsLight ? "#14000000" : "#2EFFFFFF";
        string fg = p.IsLight ? "#E6000000" : "#EFFFFFFF";
        string line = p.IsLight ? "#22000000" : "#22FFFFFF";
        string border = p.IsLight ? "#33000000" : "#33FFFFFF";

        string xaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <SolidColorBrush x:Key="MenuBg" Color="@BG@" />
  <SolidColorBrush x:Key="MenuHover" Color="@HOVER@" />
  <Style TargetType="ContextMenu">
    <Setter Property="Foreground" Value="@FG@" />
    <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI" />
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ContextMenu">
          <Border Background="{StaticResource MenuBg}" BorderBrush="@BORDER@" BorderThickness="1"
                  CornerRadius="8" Padding="3" Margin="8">
            <Border.Effect><DropShadowEffect BlurRadius="16" Opacity="0.5" ShadowDepth="3" /></Border.Effect>
            <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled" MaxHeight="680">
              <ItemsPresenter KeyboardNavigation.DirectionalNavigation="Cycle" />
            </ScrollViewer>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType="Separator">
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Separator"><Border Height="1" Background="@LINE@" Margin="10,4" /></ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType="MenuItem">
    <Setter Property="Foreground" Value="@FG@" />
    <Setter Property="Background" Value="Transparent" />
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="MenuItem">
          <Grid>
            <Border x:Name="Bd" Background="{TemplateBinding Background}" CornerRadius="6" Margin="4,1" Padding="8,6">
              <Grid>
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="16" /><ColumnDefinition Width="*" /><ColumnDefinition Width="Auto" />
                </Grid.ColumnDefinitions>
                <TextBlock x:Name="Check" Text="&#x2713;" FontSize="11" VerticalAlignment="Center" Visibility="Collapsed" />
                <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="True" VerticalAlignment="Center" />
                <TextBlock x:Name="Arrow" Grid.Column="2" Text="&#x203A;" Margin="14,0,0,0" Opacity="0.7"
                           VerticalAlignment="Center" Visibility="Collapsed" />
              </Grid>
            </Border>
            <Popup x:Name="PART_Popup" AllowsTransparency="True" Focusable="False" IsOpen="{TemplateBinding IsSubmenuOpen}"
                   Placement="Right" HorizontalOffset="0" VerticalOffset="-7" PopupAnimation="Fade">
              <Border Background="{StaticResource MenuBg}" BorderBrush="@BORDER@" BorderThickness="1"
                      CornerRadius="8" Padding="2" Margin="6">
                <Border.Effect><DropShadowEffect BlurRadius="14" Opacity="0.45" ShadowDepth="3" /></Border.Effect>
                <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle" />
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property="IsHighlighted" Value="True">
              <Setter TargetName="Bd" Property="Background" Value="{StaticResource MenuHover}" />
            </Trigger>
            <Trigger Property="IsChecked" Value="True">
              <Setter TargetName="Check" Property="Visibility" Value="Visible" />
            </Trigger>
            <Trigger Property="HasItems" Value="True">
              <Setter TargetName="Arrow" Property="Visibility" Value="Visible" />
            </Trigger>
            <Trigger Property="IsEnabled" Value="False">
              <Setter Property="Opacity" Value="0.45" />
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>
""";
        xaml = xaml.Replace("@BG@", bg).Replace("@HOVER@", hover).Replace("@FG@", fg)
                   .Replace("@LINE@", line).Replace("@BORDER@", border);
        return (ResourceDictionary)XamlReader.Parse(xaml);
    }
}
