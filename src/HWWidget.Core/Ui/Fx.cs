using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HWWidgetNext.Ui;

public static class Fx
{
    public static readonly FontFamily UiFont = new("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    public static readonly FontFamily IconFont = new("Segoe MDL2 Assets");

    public static TextBlock Text(string text, double size, Brush fg, FontWeight? weight = null,
        TextAlignment align = TextAlignment.Left, FontFamily? font = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = Math.Max(1, size),
            Foreground = fg,
            FontWeight = weight ?? FontWeights.Normal,
            TextAlignment = align,
            FontFamily = font ?? UiFont,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Ideal);
        return tb;
    }

    public static TextBlock Mono(string text, double size, Brush fg, FontWeight? weight = null,
        TextAlignment align = TextAlignment.Left)
        => Text(text, size, fg, weight ?? FontWeights.SemiBold, align, MonoFont);

    public static TextBlock Icon(string glyph, double size, Brush fg, Thickness margin = default) =>
        new()
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = Math.Max(1, size),
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = margin,
        };

    public static Border Card(double radius, Brush background, Thickness padding, Brush? border = null, double borderWidth = 1)
        => new()
        {
            CornerRadius = new CornerRadius(radius),
            Background = background,
            BorderBrush = border,
            BorderThickness = border == null ? new Thickness(0) : new Thickness(borderWidth),
            Padding = padding,
        };
}

/// <summary>Formattazioni condivise fra widget, hub e test (stesse unità della versione desktop).</summary>
public static class Formats
{
    public static string Rate(double bytesPerSecond)
    {
        if (!double.IsFinite(bytesPerSecond) || bytesPerSecond < 0) bytesPerSecond = 0;
        return bytesPerSecond >= 1073741824 ? $"{bytesPerSecond / 1073741824:0.0} GB/s"
            : bytesPerSecond >= 1048576 ? $"{bytesPerSecond / 1048576:0.0} MB/s"
            : bytesPerSecond >= 1024 ? $"{bytesPerSecond / 1024:0} KB/s"
            : $"{bytesPerSecond:0} B/s";
    }

    public static string LinkRate(double bitsPerSecond)
    {
        if (!double.IsFinite(bitsPerSecond) || bitsPerSecond <= 0) return "n/d";
        return bitsPerSecond >= 1_000_000_000 ? $"{bitsPerSecond / 1_000_000_000:0.#} Gbps"
            : bitsPerSecond >= 1_000_000 ? $"{bitsPerSecond / 1_000_000:0} Mbps"
            : $"{bitsPerSecond / 1000:0} Kbps";
    }

    public static string Memory(double usedGb, double totalGb) => $"{usedGb:0.0}/{totalGb:0.0} GB";
    public static string Percent(double value, int decimals = 0) => decimals <= 0 ? $"{value:0}%" : $"{value.ToString("0." + new string('0', decimals), CultureInfo.CurrentCulture)}%";
    public static string Temperature(double celsius) => $"{celsius:0.0} °C";
    public static string Gigahertz(double mhz) => $"{mhz / 1000:0.00} GHz";
    public static string Watts(double watts) => $"{watts:0} W";
    public static string Money(double v) => v.ToString("0.00", CultureInfo.CurrentCulture) + " $";

    public static string Tokens(double v) => v >= 1_000_000_000 ? $"{v / 1e9:0.00} G"
        : v >= 1_000_000 ? $"{v / 1e6:0.0} M"
        : v >= 1_000 ? $"{v / 1e3:0.0} K"
        : $"{v:0}";

    public static string CompactTokens(double v) => v >= 1e9 ? $"{v / 1e9:0.#}G"
        : v >= 1e6 ? $"{v / 1e6:0.#}M"
        : v >= 1e3 ? $"{v / 1e3:0.#}K"
        : $"{v:0}";

    public static string ChartLabel(double v) => v >= 1e9 ? $"{v / 1e9:0.#}G"
        : v >= 100e6 ? $"{v / 1e6:0}M"
        : v >= 1e6 ? $"{v / 1e6:0.#}M"
        : v >= 1e3 ? $"{v / 1e3:0.#}K"
        : $"{v:0}";

    public static string CurrencyMoney(double value, string currency)
    {
        string symbol = currency switch
        {
            "CNY" => "¥",
            "USD" => "$",
            "EUR" => "€",
            _ => currency.Length > 0 ? currency + " " : "$",
        };
        return symbol + value.ToString("0.00", CultureInfo.CurrentCulture);
    }
}
