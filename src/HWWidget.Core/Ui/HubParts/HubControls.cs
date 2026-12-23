using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using Brush = System.Windows.Media.Brush;

namespace HWWidgetNext.Ui;

internal enum HubFeedbackKind { Info, Ok, Warn, Error }

internal readonly record struct HubFeedback(string Text, HubFeedbackKind Kind)
{
    public static HubFeedback Empty => new("", HubFeedbackKind.Info);
}

internal sealed class NavRefs
{
    public NavRefs(Button button, TextBlock title, TextBlock subtitle)
    {
        Button = button;
        Title = title;
        Subtitle = subtitle;
    }

    public Button Button { get; }
    public TextBlock Title { get; }
    public TextBlock Subtitle { get; }
}

public partial class ControlHub
{
    private sealed class SliderRow
    {
        public StackPanel Root = null!;
        public Slider Slider = null!;
        public TextBox ValueBox = null!;
        internal bool Syncing;

        internal double Snap(double value)
        {
            double min = Slider.Minimum, max = Slider.Maximum;
            double step = Slider.TickFrequency > 0 ? Slider.TickFrequency : Slider.SmallChange;
            value = Math.Clamp(value, min, max);
            if (step <= 0) return Math.Round(value, 3);
            double steps = Math.Round((value - min) / step);
            return Math.Round(Math.Clamp(min + steps * step, min, max), 4);
        }
    }

    private sealed class KeyFieldRefs
    {
        public string Field = "";
        public PasswordBox Box = null!;
        public TextBlock Indicator = null!;
    }

    private Brush Res(string key) => (Brush)Resources[key];

    private static T WithId<T>(T element, string automationId) where T : DependencyObject
    {
        AutomationProperties.SetAutomationId(element, automationId);
        return element;
    }

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ strutture pagina

    private void PageHeader(string title, string description)
    {
        _pageTitle = new TextBlock { Text = Loc.T(title), Style = (Style)Resources["HubPageTitle"] };
        WithId(_pageTitle, "page-title");
        _page.Children.Add(_pageTitle);
        _page.Children.Add(new TextBlock { Text = Loc.T(description), Style = (Style)Resources["HubPageDesc"] });
    }

    private void SubTitle(string text) =>
        _page.Children.Add(new TextBlock { Text = Loc.T(text), Style = (Style)Resources["HubSubTitle"] });

    /// <summary>Card classica: icona + titolo/descrizione a sinistra, controllo a destra.</summary>
    private Border Card(string glyph, string title, string description, FrameworkElement control,
        string? automationId = null)
    {
        var grid = new Grid { MinHeight = 58 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock { Text = glyph, Style = (Style)Resources["HubGlyph"] };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 18, 0) };
        texts.Children.Add(new TextBlock { Text = Loc.T(title), Style = (Style)Resources["HubCardTitle"] });
        if (description.Length > 0)
            texts.Children.Add(new TextBlock { Text = Loc.T(description), Style = (Style)Resources["HubCardDesc"] });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 2);
        grid.Children.Add(control);

        var border = new Border
        {
            Style = (Style)Resources["HubCard"],
            Padding = new Thickness(16, 10, 16, 10),
            Child = grid,
        };
        if (automationId != null) WithId(border, automationId);
        return border;
    }

    /// <summary>Card con una riga di intestazione e il contenuto sotto il titolo (per colori, monitor, moduli).</summary>
    private Border CardStack(string glyph, string title, string description, FrameworkElement content,
        string? automationId = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new TextBlock { Text = glyph, Style = (Style)Resources["HubGlyph"], VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        Grid.SetColumn(icon, 0);
        grid.Children.Add(icon);

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = Loc.T(title), Style = (Style)Resources["HubCardTitle"] });
        if (description.Length > 0)
            texts.Children.Add(new TextBlock { Text = Loc.T(description), Style = (Style)Resources["HubCardDesc"] });
        content.Margin = new Thickness(0, 9, 0, 0);
        content.HorizontalAlignment = HorizontalAlignment.Stretch;
        content.VerticalAlignment = VerticalAlignment.Top;
        texts.Children.Add(content);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var border = new Border
        {
            Style = (Style)Resources["HubCard"],
            Padding = new Thickness(16, 11, 16, 10),
            Child = grid,
        };
        if (automationId != null) WithId(border, automationId);
        return border;
    }

    /// <summary>Card con il contenuto sotto l'intestazione, allineato al testo (per chiavi e form).</summary>
    private Border CardFull(string glyph, string title, string description, FrameworkElement? content = null,
        string? automationId = null)
    {
        var stack = new StackPanel();
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new TextBlock { Text = glyph, Style = (Style)Resources["HubGlyph"] };
        Grid.SetColumn(icon, 0);
        head.Children.Add(icon);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = Loc.T(title), Style = (Style)Resources["HubCardTitle"] });
        if (description.Length > 0)
            texts.Children.Add(new TextBlock { Text = Loc.T(description), Style = (Style)Resources["HubCardDesc"] });
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);
        stack.Children.Add(head);
        if (content != null)
        {
            content.Margin = new Thickness(22, 10, 0, 0);
            stack.Children.Add(content);
        }
        var border = new Border
        {
            Style = (Style)Resources["HubCard"],
            Padding = new Thickness(16, 12, 16, 14),
            Child = stack,
        };
        if (automationId != null) WithId(border, automationId);
        return border;
    }

    private TextBlock ValueText(string text, bool mono = false, string? automationId = null)
    {
        var tb = new TextBlock
        {
            Text = Loc.T(text),
            FontSize = mono ? 12 : 12.5,
            Foreground = Res("TextSecondary"),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = mono ? Fx.MonoFont : Fx.UiFont,
        };
        if (automationId != null) WithId(tb, automationId);
        return tb;
    }

    private TextBox SelectableText(string value, string automationId, string automationName, bool mono = true, string? helpText = null, bool wrap = false)
    {
        var box = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            Style = (Style)Resources["HubTextBox"],
            FontFamily = mono ? Fx.MonoFont : Fx.UiFont,
            FontSize = 11.5,
            MinHeight = 28,
            Padding = new Thickness(8, 4, 8, 4),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            // I percorsi possono essere lunghi (--data-dir): vanno a capo invece di essere tagliati.
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            ToolTip = helpText ?? value,
        };
        WithId(box, automationId);
        AutomationProperties.SetName(box, Loc.T(automationName));
        if (helpText != null) AutomationProperties.SetHelpText(box, Loc.T(helpText));
        return box;
    }

    // ------------------------------------------------------------------ bottoni

    private Button TextButton(string text, Action action, bool accent = false, bool danger = false,
        string? automationId = null, string? automationName = null, bool isDefault = false)
    {
        string label = Loc.T(text);
        var button = new Button
        {
            Content = label,
            Style = (Style)Resources[accent ? "HubAccentButton" : danger ? "HubDangerButton" : "HubButton"],
            MinWidth = 92,
            IsDefault = isDefault,
        };
        AutomationProperties.SetName(button, automationName ?? label);
        if (automationId != null) WithId(button, automationId);
        button.Click += (_, _) => action();
        return button;
    }

    private Button IconButton(string glyph, string tip, Action action, string automationName,
        string? automationId = null)
    {
        var button = new Button
        {
            Content = glyph,
            ToolTip = Loc.T(tip),
            Style = (Style)Resources["HubIconButton"],
        };
        AutomationProperties.SetName(button, Loc.T(automationName));
        AutomationProperties.SetHelpText(button, Loc.T(tip));
        if (automationId != null) WithId(button, automationId);
        button.Click += (_, _) => action();
        return button;
    }

    private Button ChoiceButton(string text, bool active, Action action, string automationName,
        string? automationId = null, string? toolTip = null)
    {
        var button = new Button
        {
            Content = Loc.T(text),
            Style = (Style)Resources["HubChoiceButton"],
            MinWidth = 92,
            Margin = new Thickness(0, 0, 8, 8),
            Tag = active ? "active" : null,
            ToolTip = toolTip ?? automationName,
        };
        AutomationProperties.SetName(button, Loc.T(automationName));
        AutomationProperties.SetItemStatus(button, active ? Loc.T("Selezionato") : "");
        if (automationId != null) WithId(button, automationId);
        button.Click += (_, _) => action();
        return button;
    }

    // ------------------------------------------------------------------ switch

    private CheckBox Switch(Func<bool> get, Action<bool> set, string automationName,
        string? automationId = null, string? helpText = null, string? label = null)
    {
        var cb = new CheckBox
        {
            IsChecked = get(),
            Content = label == null ? null : Loc.T(label),
            Style = (Style)Resources["HubToggle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(cb, Loc.T(automationName));
        if (helpText != null) AutomationProperties.SetHelpText(cb, Loc.T(helpText));
        if (automationId != null) WithId(cb, automationId);
        bool syncing = false;
        void OnToggled(object sender, RoutedEventArgs e)
        {
            // Un aggiornamento programmatico (es. sanitize che riaccende CPU) non deve riapplicare la modifica.
            if (syncing || _syncingSwitches > 0) return;
            set(cb.IsChecked == true);
            bool actual = get();
            if ((cb.IsChecked == true) != actual)
            {
                syncing = true;
                try { cb.IsChecked = actual; } finally { syncing = false; }
            }
        }
        cb.Checked += OnToggled;
        cb.Unchecked += OnToggled;
        return cb;
    }

    // ------------------------------------------------------------------ combo

    private ComboBox Combo<T>(IReadOnlyList<(T Value, string Label)> options, Func<T> get, Action<T> set,
        string automationName, string? automationId = null, double minWidth = 170, string? helpText = null)
    {
        var combo = new ComboBox
        {
            Style = (Style)Resources["HubCombo"],
            MinWidth = minWidth,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(combo, Loc.T(automationName));
        if (helpText != null) AutomationProperties.SetHelpText(combo, Loc.T(helpText));
        if (automationId != null) WithId(combo, automationId);
        T current = get();
        int selected = 0;
        for (int i = 0; i < options.Count; i++)
        {
            var (value, label) = options[i];
            combo.Items.Add(new ComboBoxItem { Content = Loc.T(label), Tag = value });
            if (EqualityComparer<T>.Default.Equals(value, current)) selected = i;
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T value }) set(value);
        };
        return combo;
    }

    // ------------------------------------------------------------------ slider

    private SliderRow SliderControl(string automationName, string automationId, double min, double max, double step,
        Func<double> get, Action<double> set)
    {
        string name = Loc.T(automationName);
        var row = new SliderRow();
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            SmallChange = step,
            LargeChange = step * 4,
            TickFrequency = step,
            IsSnapToTickEnabled = true,
            Width = 196,
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Resources["HubSlider"],
        };
        AutomationProperties.SetName(slider, name);
        WithId(slider, automationId);
        var box = new TextBox
        {
            Width = 62,
            Text = Num(get()),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Resources["HubTextBox"],
            ToolTip = Loc.T("Scrivi un valore e premi Invio"),
        };
        AutomationProperties.SetName(box, name + " — " + Loc.T("valore"));
        AutomationProperties.SetHelpText(box, Loc.T("Scrivi un valore e premi Invio"));
        WithId(box, automationId + "-value");
        row.Slider = slider;
        row.ValueBox = box;
        row.Root = new StackPanel { Orientation = Orientation.Horizontal };
        row.Root.Children.Add(slider);
        row.Root.Children.Add(box);

        slider.Value = row.Snap(get());

        void Apply(double v)
        {
            double snapped = row.Snap(v);
            box.Text = Num(snapped);
            row.Syncing = true;
            try { slider.Value = snapped; } finally { row.Syncing = false; }
            set(snapped);
        }

        void Commit()
        {
            string current = Num(get());
            string raw = box.Text.Trim();
            if (raw == current) { box.Text = current; return; }
            if (!double.TryParse(raw.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) ||
                !double.IsFinite(parsed))
            {
                box.Text = current;
                return;
            }
            Apply(parsed);
        }

        slider.ValueChanged += (_, e) =>
        {
            if (row.Syncing) return;
            double v = row.Snap(e.NewValue);
            box.Text = Num(v);
            set(v);
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Commit();
        };
        box.LostFocus += (_, _) => Commit();
        return row;
    }

    private static void SyncSlider(SliderRow? row, double actual)
    {
        if (row == null) return;
        row.Syncing = true;
        try { row.Slider.Value = row.Snap(actual); } finally { row.Syncing = false; }
        row.ValueBox.Text = Num(actual);
    }

    // ------------------------------------------------------------------ expander

    private sealed class ExpanderRefs
    {
        public StackPanel Root = null!;
        public Button Header = null!;
        public StackPanel Body = null!;
        public TextBlock Chevron = null!;
    }

    private ExpanderRefs Expander(string expanderKey, string glyph, string title, string description,
        Action<StackPanel> fillBody, string? automationId = null)
    {
        bool open = _expanded.TryGetValue(expanderKey, out bool wasOpen) && wasOpen;
        var body = new StackPanel
        {
            Margin = new Thickness(14, 2, 0, 8),
            Visibility = open ? Visibility.Visible : Visibility.Collapsed,
        };
        fillBody(body);

        var chevron = new TextBlock
        {
            Text = open ? "\uE70E" : "\uE70D",
            FontFamily = Fx.IconFont,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Res("TextSecondary"),
            Margin = new Thickness(10, 0, 0, 0),
        };

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new TextBlock { Text = glyph, Style = (Style)Resources["HubGlyph"] };
        Grid.SetColumn(icon, 0);
        head.Children.Add(icon);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = Loc.T(title), Style = (Style)Resources["HubCardTitle"] });
        if (description.Length > 0)
            texts.Children.Add(new TextBlock { Text = Loc.T(description), Style = (Style)Resources["HubCardDesc"] });
        Grid.SetColumn(texts, 1);
        head.Children.Add(texts);
        Grid.SetColumn(chevron, 2);
        head.Children.Add(chevron);

        var header = new Button
        {
            Content = head,
            Style = (Style)Resources["HubExpanderButton"],
            ToolTip = Loc.T(description),
        };
        AutomationProperties.SetName(header, Loc.T(title));
        if (automationId != null) WithId(header, automationId);

        void SyncHeader()
        {
            bool isOpen = body.Visibility == Visibility.Visible;
            chevron.Text = isOpen ? "\uE70E" : "\uE70D";
            AutomationProperties.SetItemStatus(header, isOpen ? Loc.T("Espanso") : Loc.T("Compresso"));
            AutomationProperties.SetHelpText(header, (isOpen ? Loc.T("Comprimi") : Loc.T("Espandi")) + " — " + Loc.T(description));
        }
        SyncHeader();

        header.Click += (_, _) =>
        {
            bool nowOpen = body.Visibility != Visibility.Visible;
            body.Visibility = nowOpen ? Visibility.Visible : Visibility.Collapsed;
            _expanded[expanderKey] = nowOpen;
            SyncHeader();
        };

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(body);
        return new ExpanderRefs { Root = stack, Header = header, Body = body, Chevron = chevron };
    }

    // ------------------------------------------------------------------ feedback

    private TextBlock FeedbackLabel(string automationId)
    {
        var tb = new TextBlock
        {
            Style = (Style)Resources["HubCardDesc"],
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 12,
            Visibility = Visibility.Collapsed,
        };
        WithId(tb, automationId);
        AutomationProperties.SetLiveSetting(tb, AutomationLiveSetting.Polite);
        return tb;
    }

    private void ApplyFeedback(TextBlock? target, HubFeedback feedback)
    {
        if (target == null) return;
        if (string.IsNullOrEmpty(feedback.Text))
        {
            target.Text = "";
            target.Visibility = Visibility.Collapsed;
            return;
        }
        target.Text = feedback.Text;
        target.Foreground = Res(feedback.Kind switch
        {
            HubFeedbackKind.Ok => "Ok",
            HubFeedbackKind.Warn => "Warn",
            HubFeedbackKind.Error => "Danger",
            _ => "TextSecondary",
        });
        target.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ utilità albero

    /// <summary>Primo elemento con l'AutomationId indicato, scorrendo l'albero logico (utile per test e automazione UI).</summary>
    public static FrameworkElement? FindByAutomationId(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId) return fe;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject d) continue;
            var hit = FindByAutomationId(d, automationId);
            if (hit != null) return hit;
        }
        return null;
    }

    private void FocusAfterBuild(string automationId) => _focusAfterBuildId = automationId;

    private static void FocusElement(FrameworkElement? element)
    {
        if (element == null) return;
        try { element.Focus(); } catch { }
    }

    private void ReportError(string message, Exception? ex = null)
    {
        string text = ex == null ? message : message + ": " + ex.Message;
        _lastError = text;
        // Nei test l'Hub non è mostrato: niente finestre modali che bloccherebbero il runner.
        if (!IsVisible) return;
        try
        {
            MessageBox.Show(this, text, AppPaths.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch { }
    }
}
