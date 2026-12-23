using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HWWidgetNext.Infrastructure;

namespace HWWidgetNext.Services;

public sealed record LanguageOption(string Code, string Name);

/// <summary>
/// Catalogo UI caricato da risorsa embedded. Le chiavi sono le stringhe italiane
/// storiche; le traduzioni esistenti sono state riportate come dati e le nuove voci
/// ricadono sull'italiano (o sull'inglese quando disponibile).
/// </summary>
public static class Loc
{
    private static readonly Dictionary<string, Dictionary<string, string>> Entries = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ItalianToKey = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> EnglishToKey = new(StringComparer.Ordinal);
    private static readonly List<LanguageOption> LanguageList = new();
    private static string _current = "it-IT";
    private static string? _languageFile;
    private static bool _loaded;

    public static IReadOnlyList<LanguageOption> Languages
    {
        get { EnsureLoaded(); return LanguageList; }
    }

    public static string Current
    {
        get { EnsureLoaded(); return _current; }
    }

    public static bool IsRtl => Current is "ar-SA";

    public static void Initialize(AppPaths paths)
    {
        _languageFile = paths.LanguageFile;
        EnsureLoaded();
        string code = "it-IT";
        try
        {
            if (File.Exists(_languageFile))
            {
                string candidate = File.ReadAllText(_languageFile).Trim();
                if (LanguageList.Any(l => l.Code == candidate)) code = candidate;
            }
        }
        catch { }
        _current = code;
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("HWWidgetNext.localization.json");
            if (stream == null) throw new InvalidOperationException("Catalogo localizzazione mancante");
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.TryGetProperty("languages", out var langs))
            {
                foreach (var l in langs.EnumerateArray())
                {
                    string code = l.GetProperty("code").GetString() ?? "";
                    string name = l.GetProperty("name").GetString() ?? code;
                    if (code.Length > 0) LanguageList.Add(new LanguageOption(code, name));
                }
            }
            if (LanguageList.Count == 0) LanguageList.Add(new LanguageOption("it-IT", "Italiano"));
            if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in entries.EnumerateObject())
                {
                    var map = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var v in prop.Value.EnumerateObject())
                        if (v.Value.ValueKind == JsonValueKind.String)
                            map[v.Name] = v.Value.GetString() ?? "";
                    Entries[prop.Name] = map;
                    if (map.TryGetValue("it-IT", out var it) && it.Length > 0) ItalianToKey.TryAdd(it, prop.Name);
                    if (map.TryGetValue("en-GB", out var en) && en.Length > 0) EnglishToKey.TryAdd(en, prop.Name);
                }
            }
        }
        catch
        {
            // Fallback minimale: l'app deve restare usabile anche se la risorsa fosse assente.
            if (LanguageList.Count == 0) LanguageList.Add(new LanguageOption("it-IT", "Italiano"));
        }
    }

    public static void Set(string code)
    {
        EnsureLoaded();
        if (!LanguageList.Any(l => l.Code == code)) code = "it-IT";
        _current = code;
        try
        {
            if (_languageFile != null)
                AtomicFile.WriteAllText(_languageFile, code);
        }
        catch { }
    }

    public static string T(string source)
    {
        EnsureLoaded();
        if (string.IsNullOrEmpty(source)) return source;
        string? key = null;
        if (!ItalianToKey.TryGetValue(source, out key) && !EnglishToKey.TryGetValue(source, out key) && !Entries.ContainsKey(source))
            return source;
        if (key == null) return source;
        var map = Entries[key];
        string lang = _current == "en-US" ? "en-GB" : _current;
        if (map.TryGetValue(lang, out var value) && !string.IsNullOrEmpty(value)) return value;
        if (lang != "it-IT" && map.TryGetValue("en-GB", out var en) && !string.IsNullOrEmpty(en)) return en;
        if (map.TryGetValue("it-IT", out var it) && !string.IsNullOrEmpty(it)) return it;
        return source;
    }

    public static string F(string format, params object?[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, T(format), args);

    /// <summary>Traduzione leggera per alberi già costruiti (menu dinamici, messaggi).</summary>
    public static void Apply(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        Walk(root, seen, 0);
    }

    private static void Walk(DependencyObject d, HashSet<DependencyObject> seen, int depth)
    {
        if (depth > 96 || !seen.Add(d)) return;
        switch (d)
        {
            case Window w:
                w.Title = T(w.Title);
                break;
            case TextBlock tb:
                tb.Text = T(tb.Text);
                break;
            case ContentControl cc when cc.Content is string s:
                cc.Content = T(s);
                break;
            case HeaderedContentControl hc when hc.Header is string h:
                hc.Header = T(h);
                break;
            case FrameworkElement fe when fe.ToolTip is string tip:
                fe.ToolTip = T(tip);
                break;
        }
        if (d is FrameworkElement rtl)
        {
            var direction = IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (rtl.FlowDirection != direction) rtl.FlowDirection = direction;
        }
        if (d is ComboBox or System.Windows.Controls.Primitives.Popup) return;
        foreach (var child in LogicalTreeHelper.GetChildren(d))
            if (child is DependencyObject o) Walk(o, seen, depth + 1);
        if (d is Visual)
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
                Walk(VisualTreeHelper.GetChild(d, i), seen, depth + 1);
    }
}
