using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Windows.Media;
using HWWidgetNext.Models;
using Microsoft.Win32;

namespace HWWidgetNext.Ui;

public sealed record Swatch(string Name, string Hex);

/// <summary>Palette storica del widget, con brush congelati e cache per colore.</summary>
public sealed class Palette
{
    public static readonly Swatch[] SwatchList =
    [
        new("Blu", "#4CC2FF"), new("Verde", "#5CD66E"), new("Ambra", "#FFB84D"),
        new("Rosso", "#FF5B5B"), new("Viola", "#A78BFA"), new("Turchese", "#4FD1C5"),
        new("Rosa", "#FF7AC6"), new("Grigio", "#B0B6BF"),
    ];

    public bool IsLight { get; init; }
    public Color Panel { get; init; }
    public Color PanelBorder { get; init; }
    public Color Card { get; init; }
    public Color Text { get; init; }
    public Color TextDim { get; init; }
    public Color Track { get; init; }
    public Color NetDown { get; init; }
    public Color NetUp { get; init; }
    public Color Cpu { get; init; }
    public Color Gpu { get; init; }
    public Color GpuAlt { get; init; }
    public Color Ram { get; init; }
    public Color Watt { get; init; }
    public Color Ok { get; init; }
    public Color Warn { get; init; }
    public Color Bad { get; init; }

    public static bool SystemUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return Convert.ToInt32(k?.GetValue("SystemUsesLightTheme") ?? 0) == 1;
        }
        catch { return false; }
    }

    public static Palette For(AppTheme theme) =>
        theme == AppTheme.Light || (theme == AppTheme.System && SystemUsesLightTheme()) ? Light : Dark;

    public static Palette Dark { get; } = new()
    {
        IsLight = false,
        Panel = C(0xFF, 0x18, 0x18, 0x18),
        PanelBorder = C(0x24, 0xFF, 0xFF, 0xFF),
        Card = C(0x1E, 0xFF, 0xFF, 0xFF),
        Text = C(0xF2, 0xFF, 0xFF, 0xFF),
        TextDim = C(0xA6, 0xFF, 0xFF, 0xFF),
        Track = C(0x2E, 0xFF, 0xFF, 0xFF),
        NetDown = C(0xFF, 0x4C, 0xC2, 0xFF),
        NetUp = C(0xFF, 0x6C, 0xCB, 0x5F),
        Cpu = C(0xFF, 0xA7, 0x8B, 0xFA),
        Gpu = C(0xFF, 0xFF, 0xB8, 0x4D),
        GpuAlt = C(0xFF, 0x8F, 0xA6, 0xC6),
        Ram = C(0xFF, 0x4F, 0xD1, 0xC5),
        Watt = C(0xFF, 0xFF, 0x8A, 0x65),
        Ok = C(0xFF, 0x5C, 0xD6, 0x6E),
        Warn = C(0xFF, 0xFF, 0xC1, 0x07),
        Bad = C(0xFF, 0xFF, 0x5B, 0x5B),
    };

    public static Palette Light { get; } = new()
    {
        IsLight = true,
        Panel = C(0xFF, 0xFA, 0xFA, 0xFA),
        PanelBorder = C(0x1F, 0x00, 0x00, 0x00),
        Card = C(0x14, 0x00, 0x00, 0x00),
        Text = C(0xE6, 0x00, 0x00, 0x00),
        TextDim = C(0x99, 0x00, 0x00, 0x00),
        Track = C(0x22, 0x00, 0x00, 0x00),
        NetDown = C(0xFF, 0x0A, 0x84, 0xFF),
        NetUp = C(0xFF, 0x28, 0xA7, 0x45),
        Cpu = C(0xFF, 0x6B, 0x4A, 0xE8),
        Gpu = C(0xFF, 0xD1, 0x7A, 0x00),
        GpuAlt = C(0xFF, 0x5B, 0x72, 0x94),
        Ram = C(0xFF, 0x00, 0x8F, 0x86),
        Watt = C(0xFF, 0xE0, 0x5A, 0x1E),
        Ok = C(0xFF, 0x1E, 0x9E, 0x4A),
        Warn = C(0xFF, 0xC0, 0x8A, 0x00),
        Bad = C(0xFF, 0xD3, 0x2F, 0x2F),
    };

    public static Color C(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
}

public static class ColorUtil
{
    private static readonly ConcurrentDictionary<uint, SolidColorBrush> BrushCache = new();

    public static Color FromHex(string? hex, Color fallback)
    {
        if (hex is { Length: 7 } && hex[0] == '#')
        {
            try
            {
                byte r = Convert.ToByte(hex.Substring(1, 2), 16);
                byte g = Convert.ToByte(hex.Substring(3, 2), 16);
                byte b = Convert.ToByte(hex.Substring(5, 2), 16);
                return Color.FromRgb(r, g, b);
            }
            catch { }
        }
        return fallback;
    }

    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
    public static Color WithAlpha(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(Math.Round(alpha * 255), 0, 255), c.R, c.G, c.B);

    public static SolidColorBrush Brush(Color c)
    {
        uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        return BrushCache.GetOrAdd(key, static k =>
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(k >> 24), (byte)(k >> 16), (byte)(k >> 8), (byte)k));
            b.Freeze();
            return b;
        });
    }

    public static SolidColorBrush Brush(Color c, byte alpha) => Brush(WithAlpha(c, alpha));
    public static SolidColorBrush Brush(string hex, Color fallback) => Brush(FromHex(hex, fallback));
}
