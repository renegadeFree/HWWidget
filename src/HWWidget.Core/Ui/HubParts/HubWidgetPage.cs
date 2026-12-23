using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using WF = System.Windows.Forms;
using Brush = System.Windows.Media.Brush;

namespace HWWidgetNext.Ui;

public partial class ControlHub
{
    // Riferimenti vivi della pagina widget (azzerati a ogni Rebuild).
    private SliderRow? _widthSlider;
    private SliderRow? _heightSlider;
    private StackPanel? _orderBody;
    private readonly Dictionary<(string Key, int Delta), Button> _orderButtons = new();
    private readonly Dictionary<string, ColorPickerRefs> _colorPickers = new(StringComparer.Ordinal);
    private readonly List<(string Device, Button Button)> _monitorButtons = new();
    private readonly List<(CheckBox Box, Func<bool> Get)> _elementSwitches = new();

    private sealed class ColorPickerRefs
    {
        public Button Auto = null!;
        public TextBox HexBox = null!;
        public TextBlock Error = null!;
        public Dictionary<string, Border> Rings = new(StringComparer.Ordinal);
        public Dictionary<string, Button> Swatches = new(StringComparer.Ordinal);
    }

    private void ResetWidgetRefs()
    {
        _widthSlider = null;
        _heightSlider = null;
        _orderBody = null;
        _orderButtons.Clear();
        _colorPickers.Clear();
        _monitorButtons.Clear();
        _elementSwitches.Clear();
    }

    /// <summary>
    /// Riallinea gli switch degli elementi allo stato reale della config dopo il sanitize
    /// (es. spegnendo l'ultimo elemento visibile, la CPU viene riaccesa automaticamente).
    /// </summary>
    private void SyncElementSwitches()
    {
        if (_elementSwitches.Count == 0) return;
        _syncingSwitches++;
        try
        {
            foreach (var (box, get) in _elementSwitches)
            {
                bool actual = get();
                if ((box.IsChecked == true) != actual) box.IsChecked = actual;
            }
        }
        finally { _syncingSwitches--; }
    }

    private void SyncWidgetGeometrySliders(WidgetWindow w)
    {
        SyncSlider(_widthSlider, w.Width);
        SyncSlider(_heightSlider, w.Height);
    }

    // ------------------------------------------------------------------ pagina widget

    private void BuildWidgetPage(WidgetWindow w)
    {
        var c = w.Config;
        PageHeader($"Widget \u201C{Loc.T(c.DisplayName)}\u201D",
            "Modifiche applicate subito: quello che cambi qui si vede immediatamente sul widget.");

        BuildWidgetActions(w);
        BuildWidgetComposition(w);
        BuildWidgetDimensions(w);
        BuildWidgetGraphs(w);
        BuildWidgetColors(w);
        BuildWidgetBehavior(w);
    }

    private void BuildWidgetActions(WidgetWindow w)
    {
        SubTitle("Azioni");
        _page.Children.Add(Card("\uE8A7", "Porta in primo piano", "Mostra e attiva questo widget.",
            TextButton("Porta davanti", () =>
            {
                try { w.BringToFront(); }
                catch (Exception ex) { ReportError(Loc.T("Impossibile portare in primo piano il widget"), ex); }
            }, automationId: "btn-bring-front", automationName: "Porta davanti")));
        _page.Children.Add(Card("\uE7C4", "Adatta l'altezza al contenuto", "Ridimensiona la finestra per contenere tutte le sezioni.",
            TextButton("Adatta", () =>
            {
                try { w.FitHeightNow(); }
                catch (Exception ex) { ReportError(Loc.T("Impossibile adattare l'altezza del widget"), ex); }
                SyncWidgetGeometrySliders(w);
            }, automationId: "btn-fit-height", automationName: "Adatta l'altezza al contenuto")));
        _page.Children.Add(Card("\uE74D", "Chiudi questo widget", "La configurazione resta salvata e si può riaprire da Impostazioni app.",
            TextButton("Chiudi", () => CloseWidgetFromHub(w),
                automationId: "btn-close-widget", automationName: "Chiudi questo widget")));
    }

    private void CloseWidgetFromHub(WidgetWindow w)
    {
        if (_closed) return;
        RunWidgetOperation(() => w.RequestClose());
        Rebuild();
    }

    private void BuildWidgetComposition(WidgetWindow w)
    {
        var c = w.Config;
        SubTitle("Composizione");

        // --- Nome: si salva su Invio o perdita di focus, aggiornando elenco e titolo senza ricreare la pagina.
        var nameBox = new TextBox
        {
            Text = c.Name,
            Width = 176,
            MaxLength = 64,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Resources["HubTextBox"],
            ToolTip = Loc.T("Compare nell'elenco a sinistra. Vuoto = nome dedotto dagli elementi visibili."),
        };
        WithId(nameBox, "widget-name");
        AutomationProperties.SetName(nameBox, Loc.T("Nome del widget"));
        AutomationProperties.SetHelpText(nameBox, Loc.T("Compare nell'elenco a sinistra. Vuoto = nome dedotto dagli elementi visibili."));
        void CommitName()
        {
            if (_closed) return;
            string wanted = nameBox.Text.Trim();
            if (wanted.Length > 64) wanted = wanted[..64].Trim();
            if (string.Equals(wanted, c.Name, StringComparison.Ordinal))
            {
                if (!string.Equals(nameBox.Text, c.Name, StringComparison.Ordinal)) nameBox.Text = c.Name;
                return;
            }
            c.Name = wanted;
            ApplyWidgetLive(w);
            nameBox.Text = c.Name; // valore sanificato (trim, controlli, lunghezza)
        }
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitName();
        };
        nameBox.LostFocus += (_, _) => { if (!_closed) CommitName(); };
        _page.Children.Add(Card("\uE8AC", "Nome del widget",
            "Compare nell'elenco a sinistra. Vuoto = nome dedotto dagli elementi visibili.", nameBox, automationId: "card-name"));

        var layoutCombo = Combo(HubOptions.Layouts, () => c.Layout, v =>
        {
            c.Layout = v;
            ApplyWidgetLive(w);
            RefreshOrderRows(w, null);
        }, "Layout", "widget-layout", 176);
        _page.Children.Add(Card("\uE8A9", "Layout", "Come sono disegnati i dati.", layoutCombo, automationId: "card-layout"));

        var themeCombo = Combo(HubOptions.Themes, () => c.Theme, v =>
        {
            c.Theme = v;
            ApplyWidgetLive(w);
        }, "Tema", "widget-theme", 176);
        _page.Children.Add(Card("\uE790", "Tema", "Chiaro, scuro o come Windows.", themeCombo, automationId: "card-theme"));

        var materialCombo = Combo(HubOptions.Backdrops, () => c.Backdrop, v =>
        {
            c.Backdrop = v;
            ApplyWidgetLive(w);
        }, "Materiale", "widget-material", 176);
        _page.Children.Add(Card("\uE7E6", "Materiale", "Acrylic sfocato è quello che resta sfocato anche senza focus.", materialCombo, automationId: "card-material"));

        // --- Elementi visibili
        var elementsExpander = Expander("elements:" + w.InstanceId, "\uE71D", "Elementi visibili", "Scegli cosa mostrare in questo widget.", body =>
        {
            void Element(string glyph, string title, Func<bool> get, Action<bool> set, string toggleId, string help)
            {
                var toggle = Switch(get, v =>
                {
                    set(v);
                    ApplyWidgetLive(w);
                    RefreshOrderRows(w, null);
                }, Loc.T("Mostra") + " " + Loc.T(title), toggleId, help);
                _elementSwitches.Add((toggle, get));
                body.Children.Add(Card(glyph, title, "", toggle));
            }

            Element("\uE968", "Rete", () => c.ShowNetwork, v => c.ShowNetwork = v, "toggle-net", "Rete: upload e download dell'adattatore attivo.");
            Element("\uE950", "CPU", () => c.ShowCpu, v => c.ShowCpu = v, "toggle-cpu", "Utilizzo e frequenza della CPU.");
            Element("\uE7FC", "GPU", () => c.ShowGpu, v => c.ShowGpu = v, "toggle-gpu", "Utilizzo, temperatura e VRAM della GPU.");
            Element("\uE964", "RAM", () => c.ShowRam, v => c.ShowRam = v, "toggle-ram", "Memoria utilizzata e frequenza.");
            Element("\uEDA2", "Disco", () => c.ShowDisk, v => c.ShowDisk = v, "toggle-disk", "Lettura e scrittura del disco.");
            Element("\uE9D2", "DeepSeek (saldo, uso e spesa del mese)", () => c.ShowDeepSeek, v => c.ShowDeepSeek = v, "toggle-ds", "Saldo, uso e spesa del mese di DeepSeek.");
            Element("\uE9D2", "Metriche secondarie", () => c.ShowSecondary, v => c.ShowSecondary = v, "toggle-secondary", "Dettagli aggiuntivi accanto ai valori principali.");
            Element("\uE8A7", "Titolo \u201CHW Widget\u201D nel pannello", () => c.ShowTitle, v => c.ShowTitle = v, "toggle-title", "Mostra l'intestazione \u201CHW Widget\u201D nel pannello.");
        }, automationId: "expander-elements");
        _page.Children.Add(elementsExpander.Root);

        // --- Sezione AI
        var aiExpander = Expander("ai:" + w.InstanceId, "\uE945", "Sezione AI",
            "Solo numeri, senza grafici: budget rimasto, budget consumato e token totali. Spegnendo un fornitore le sue righe spariscono dal widget.", body =>
        {
            body.Children.Add(Card("\uE945", "Mostra la sezione AI", "",
                Switch(() => c.ShowAi, v => { c.ShowAi = v; ApplyWidgetLive(w); }, "Mostra la sezione AI", "toggle-show-ai",
                    "Aggiunge al widget la sezione con budget e token totali.")));

            void Provider(string provider, string title, string toggleId, string help) =>
                body.Children.Add(Card("\uE9D9", title, "",
                    Switch(() => c.AiProviders.Contains(provider, StringComparer.Ordinal), v =>
                    {
                        if (v)
                        {
                            if (!c.AiProviders.Contains(provider, StringComparer.Ordinal)) c.AiProviders.Add(provider);
                        }
                        else
                        {
                            c.AiProviders.RemoveAll(p => string.Equals(p, provider, StringComparison.Ordinal));
                        }
                        ApplyWidgetLive(w);
                    }, Loc.T("Mostra") + " " + Loc.T(title), toggleId, help)));

            Provider("deepseek", "DeepSeek (saldo API)", "toggle-provider-deepseek", "Mostra il saldo API DeepSeek nella sezione AI.");
            Provider("openai", "ChatGPT (spesa API + token dei log)", "toggle-provider-openai", "Mostra la spesa API OpenAI e i token letti dai log locali di ChatGPT.");
            Provider("anthropic", "Claude (spesa API + token dei log)", "toggle-provider-anthropic", "Mostra la spesa API Anthropic e i token letti dai log locali di Claude.");

            body.Children.Add(Card("\uE8C7", "Budget mensile DeepSeek (USD)", "", BudgetField(w, "deepseek", "budget-deepseek")));
            body.Children.Add(Card("\uE8C7", "Budget mensile ChatGPT (USD)", "", BudgetField(w, "openai", "budget-openai")));
            body.Children.Add(Card("\uE8C7", "Budget mensile Claude (USD)", "", BudgetField(w, "anthropic", "budget-anthropic")));
        }, automationId: "expander-ai");
        _page.Children.Add(aiExpander.Root);

        // --- Ordine elementi
        var orderExpander = Expander("order:" + w.InstanceId, "\uE8CB", "Ordine degli elementi", "Sposta le sezioni su e giù (primo = in alto).", body =>
        {
            _orderBody = body;
            RefreshOrderRows(w, null);
        }, automationId: "expander-order");
        _orderBody = orderExpander.Body;
        _page.Children.Add(orderExpander.Root);
    }

    // ------------------------------------------------------------------ ordine elementi (aggiornato in place)

    private void RefreshOrderRows(WidgetWindow w, (string Key, int Delta)? focus)
    {
        if (_orderBody == null) return;
        _orderBody.Children.Clear();
        _orderButtons.Clear();
        var c = w.Config;
        var elements = c.Elements;
        int n = elements.Count;
        for (int i = 0; i < n; i++)
        {
            string key = elements[i];
            var meter = HubOptions.Meter(key);
            string name = Loc.T(meter.Name);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var up = IconButton("\uE70E", "Sposta su", () => MoveOrder(w, key, -1), Loc.T("Sposta su") + " " + name, "order-up-" + key);
            var down = IconButton("\uE70D", "Sposta giù", () => MoveOrder(w, key, +1), Loc.T("Sposta giù") + " " + name, "order-down-" + key);
            up.Margin = new Thickness(0, 0, 6, 0);
            up.IsEnabled = i > 0;
            down.IsEnabled = i < n - 1;
            AutomationProperties.SetItemStatus(up, i <= 0 ? Loc.T("Già in prima posizione") : "");
            AutomationProperties.SetItemStatus(down, i >= n - 1 ? Loc.T("Già in ultima posizione") : "");
            row.Children.Add(up);
            row.Children.Add(down);
            _orderButtons[(key, -1)] = up;
            _orderButtons[(key, +1)] = down;
            _orderBody.Children.Add(Card(meter.Glyph, meter.Name, "", row, automationId: "order-row-" + key));
        }

        if (focus is { } f)
        {
            string preferred = "order-" + (f.Delta < 0 ? "up" : "down") + "-" + f.Key;
            string fallback = "order-" + (f.Delta < 0 ? "down" : "up") + "-" + f.Key;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                if (_closed || _orderBody == null) return;
                var target = FindByAutomationId(_orderBody, preferred) as Button;
                if (target == null || !target.IsEnabled) target = FindByAutomationId(_orderBody, fallback) as Button;
                FocusElement(target);
            }));
        }
    }

    private void MoveOrder(WidgetWindow w, string key, int delta)
    {
        w.Config.MoveElement(key, delta);
        ApplyWidgetLive(w);
        RefreshOrderRows(w, (key, delta));
    }

    // ------------------------------------------------------------------ budget mensili (validazione inline)

    private StackPanel BudgetField(WidgetWindow w, string provider, string automationId)
    {
        var c = w.Config;
        string label = provider switch
        {
            "deepseek" => "Budget mensile DeepSeek (USD)",
            "openai" => "Budget mensile ChatGPT (USD)",
            _ => "Budget mensile Claude (USD)",
        };
        const string help = "Importo mensile in USD che vuoi tenere sotto controllo (0 = non impostato). Il widget mostra budget rimasto = budget meno speso del mese.";
        var group = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 240 };
        var box = new TextBox
        {
            Width = 96,
            Text = Num(c.AiBudget(provider)),
            TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = (Style)Resources["HubTextBox"],
            ToolTip = Loc.T(help),
        };
        WithId(box, automationId);
        AutomationProperties.SetName(box, Loc.T(label));
        AutomationProperties.SetHelpText(box, Loc.T(help));
        var error = new TextBlock
        {
            FontSize = 11,
            Foreground = Res("Danger"),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed,
            MaxWidth = 240,
        };
        WithId(error, automationId + "-error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);

        void ClearError()
        {
            box.Tag = null;
            error.Text = "";
            error.Visibility = Visibility.Collapsed;
            AutomationProperties.SetHelpText(box, Loc.T(help));
        }
        void ShowError(string message)
        {
            box.Tag = "error";
            error.Text = message;
            error.Visibility = Visibility.Visible;
            AutomationProperties.SetHelpText(box, message);
        }
        void Commit()
        {
            if (_closed) return;
            string raw = box.Text.Trim();
            if (!HubValidation.TryParseBudget(raw, out double value))
            {
                ShowError(Loc.T("Importo non valido: usa un numero tra 0 e 1.000.000 (0 = non impostato)."));
                return;
            }
            ClearError();
            double before = c.AiBudget(provider);
            if (Math.Abs(before - value) < 0.0001)
            {
                box.Text = Num(value);
                return;
            }
            c.AiBudgets[provider] = value;
            ApplyWidgetLive(w);
            box.Text = Num(c.AiBudget(provider));
        }

        box.TextChanged += (_, _) => { if (box.Tag as string == "error") ClearError(); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Commit();
        };
        box.LostFocus += (_, _) => { if (!_closed) Commit(); };

        group.Children.Add(box);
        group.Children.Add(error);
        return group;
    }

    // ------------------------------------------------------------------ dimensioni

    private void BuildWidgetDimensions(WidgetWindow w)
    {
        var c = w.Config;
        SubTitle("Dimensioni");

        _page.Children.Add(Card("\uE8A9", "Scala generale", "Ingrandisce o riduce tutto il widget.",
            SliderControl("Scala generale", "slider-ui-scale", 0.5, 2.5, 0.05, () => c.UiScale,
                v => { c.UiScale = v; ApplyWidgetLive(w); }).Root));
        _page.Children.Add(Card("\uE8D3", "Dimensione testo", "Solo i testi.",
            SliderControl("Dimensione testo", "slider-text-scale", 0.6, 2.2, 0.05, () => c.TextScale,
                v => { c.TextScale = v; ApplyWidgetLive(w); }).Root));
        _page.Children.Add(Card("\uE7C4", "Altezza elementi", "Spazio verticale delle righe.",
            SliderControl("Altezza elementi", "slider-row-scale", 0.6, 3, 0.05, () => c.RowScale,
                v => { c.RowScale = v; ApplyWidgetLive(w); }).Root));

        _widthSlider = SliderControl("Larghezza finestra", "slider-width", 180, 1200, 10, () => w.Width, v =>
        {
            try { w.SetWindowSize(width: v); }
            catch (Exception ex) { ReportError(Loc.T("Impossibile ridimensionare il widget"), ex); }
            SyncWidgetGeometrySliders(w);
        });
        _page.Children.Add(Card("\uE7C4", "Larghezza finestra", "In pixel.", _widthSlider.Root));

        _heightSlider = SliderControl("Altezza finestra", "slider-height", 120, 1400, 10, () => w.Height, v =>
        {
            try { w.SetWindowSize(height: v); }
            catch (Exception ex) { ReportError(Loc.T("Impossibile ridimensionare il widget"), ex); }
            SyncWidgetGeometrySliders(w);
        });
        _page.Children.Add(Card("\uE7C4", "Altezza finestra", "In pixel.", _heightSlider.Root));

        _page.Children.Add(Card("\uE790", "Opacità pannello", "Da trasparente a pannello pieno.",
            SliderControl("Opacità pannello", "slider-opacity", 0, 1, 0.05, () => c.PanelOpacity,
                v => { c.PanelOpacity = v; ApplyWidgetLive(w); }).Root));
    }

    // ------------------------------------------------------------------ grafici

    private void BuildWidgetGraphs(WidgetWindow w)
    {
        var c = w.Config;
        SubTitle("Grafici");
        _page.Children.Add(Card("\uE9D2", "Stile", "Come viene disegnato l'andamento.",
            Combo(HubOptions.GraphStyles, () => c.GraphStyle, v => { c.GraphStyle = v; ApplyWidgetLive(w); },
                "Stile dei grafici", "combo-graph-style", 176)));
        _page.Children.Add(Card("\uE916", "Durata", "Quanti secondi mostrare.",
            Combo(HubOptions.Durations, () => c.GraphSeconds, v => { c.GraphSeconds = v; ApplyWidgetLive(w); },
                "Durata dei grafici", "combo-graph-duration", 176)));
        _page.Children.Add(Card("\uE895", "Aggiornamento", "Intervallo di campionamento.",
            Combo(HubOptions.Intervals, () => c.IntervalSeconds, v => { c.IntervalSeconds = v; ApplyWidgetLive(w); },
                "Intervallo di aggiornamento", "combo-graph-interval", 176)));
        _page.Children.Add(Card("\uE8A9", "Larghezza grafici", "Rapporto rispetto ai testi.",
            SliderControl("Larghezza grafici", "slider-graph-width", 0.3, 4, 0.1, () => c.GraphWidthScale,
                v => { c.GraphWidthScale = v; ApplyWidgetLive(w); }).Root));
        _page.Children.Add(Card("\uE8A9", "Altezza grafici", "Altezza dei mini-grafici.",
            SliderControl("Altezza grafici", "slider-graph-height", 0.4, 3, 0.1, () => c.GraphHeightScale,
                v => { c.GraphHeightScale = v; ApplyWidgetLive(w); }).Root));
    }

    // ------------------------------------------------------------------ colori dei misuratori

    private void BuildWidgetColors(WidgetWindow w)
    {
        SubTitle("Colori dei misuratori");
        foreach (var meter in HubOptions.Meters)
            _page.Children.Add(BuildColorCard(w, meter));
    }

    private Border BuildColorCard(WidgetWindow w, HubOptions.MeterInfo meter)
    {
        var c = w.Config;
        string key = meter.Key;
        string name = Loc.T(meter.Name);
        var refs = new ColorPickerRefs();
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };

        string current = c.ColorOf(key);
        var auto = new Button
        {
            Content = Loc.T("Automatico"),
            Style = (Style)Resources["HubChoiceButton"],
            MinWidth = 96,
            Margin = new Thickness(0, 0, 8, 6),
            Tag = current == "auto" ? "active" : null,
            ToolTip = Loc.T("Automatico = verde/ambra/rosso in base al valore."),
        };
        WithId(auto, "color-auto-" + key);
        AutomationProperties.SetName(auto, Loc.T("Colore") + " " + name + ": " + Loc.T("Automatico"));
        AutomationProperties.SetHelpText(auto, Loc.T(meter.ColorHelp));
        AutomationProperties.SetItemStatus(auto, current == "auto" ? Loc.T("Selezionato") : "");
        auto.Click += (_, _) => SetMeterColor(w, key, "auto");
        refs.Auto = auto;
        wrap.Children.Add(auto);

        foreach (var swatch in Palette.SwatchList)
        {
            string hex = swatch.Hex.ToUpperInvariant();
            var ring = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(2),
                BorderBrush = Brushes.Transparent,
                Child = new Border
                {
                    Width = 14,
                    Height = 14,
                    CornerRadius = new CornerRadius(7),
                    Background = ColorUtil.Brush(ColorUtil.FromHex(hex, Colors.White)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            var chip = new Button
            {
                Content = ring,
                Style = (Style)Resources["HubIconButton"],
                Width = 30,
                Height = 30,
                MinHeight = 30,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 2, 6),
                ToolTip = Loc.T(swatch.Name) + " · " + hex,
            };
            WithId(chip, "color-swatch-" + key + "-" + hex.TrimStart('#').ToLowerInvariant());
            AutomationProperties.SetName(chip, Loc.T("Colore") + " " + name + ": " + Loc.T(swatch.Name) + " (" + hex + ")");
            AutomationProperties.SetHelpText(chip, Loc.T("Imposta il colore del misuratore."));
            AutomationProperties.SetItemStatus(chip, string.Equals(current, hex, StringComparison.OrdinalIgnoreCase) ? Loc.T("Selezionato") : "");
            chip.Click += (_, _) => SetMeterColor(w, key, hex);
            refs.Rings[hex] = ring;
            refs.Swatches[hex] = chip;
            wrap.Children.Add(chip);
        }

        var hexBox = new TextBox
        {
            Width = 96,
            Style = (Style)Resources["HubTextBox"],
            Margin = new Thickness(4, 0, 0, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Text = current == "auto" ? "auto" : current,
            ToolTip = Loc.T("Codice colore esadecimale, es. #4CC2FF (oppure \u201Cauto\u201D)"),
        };
        WithId(hexBox, "color-hex-" + key);
        AutomationProperties.SetName(hexBox, Loc.T("Codice colore") + " " + name);
        AutomationProperties.SetHelpText(hexBox, Loc.T("Codice esadecimale #RRGGBB oppure auto. Premi Invio per applicare."));
        refs.HexBox = hexBox;

        var error = new TextBlock
        {
            FontSize = 11,
            Foreground = Res("Danger"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 2),
            Visibility = Visibility.Collapsed,
        };
        WithId(error, "color-error-" + key);
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        refs.Error = error;

        void ClearError()
        {
            hexBox.Tag = null;
            error.Text = "";
            error.Visibility = Visibility.Collapsed;
        }
        void CommitHex()
        {
            if (_closed) return;
            string raw = hexBox.Text.Trim();
            if (!HubValidation.TryParseColorChoice(raw, out string choice))
            {
                hexBox.Tag = "error";
                error.Text = Loc.T("Valore non valido: usa #RRGGBB oppure auto.");
                error.Visibility = Visibility.Visible;
                return;
            }
            ClearError();
            SetMeterColor(w, key, choice);
        }

        hexBox.TextChanged += (_, _) => { if (hexBox.Tag as string == "error") ClearError(); };
        hexBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitHex();
        };
        hexBox.LostFocus += (_, _) => { if (!_closed) CommitHex(); };
        wrap.Children.Add(hexBox);

        var stack = new StackPanel();
        stack.Children.Add(wrap);
        stack.Children.Add(error);
        _colorPickers[key] = refs;
        return CardStack(meter.Glyph, meter.Name, meter.ColorHelp, stack, automationId: "color-card-" + key);
    }

    private void SetMeterColor(WidgetWindow w, string key, string choice)
    {
        if (_closed) return;
        var c = w.Config;
        string current = c.ColorOf(key);
        if (choice == "auto")
        {
            if (current == "auto") { RefreshColorPicker(w, key); return; }
            c.Colors.Remove(key);
        }
        else
        {
            if (string.Equals(current, choice, StringComparison.OrdinalIgnoreCase)) { RefreshColorPicker(w, key); return; }
            c.Colors[key] = choice;
        }
        ApplyWidgetLive(w);
        RefreshColorPicker(w, key);
    }

    private void RefreshColorPicker(WidgetWindow w, string key)
    {
        if (!_colorPickers.TryGetValue(key, out var refs)) return;
        string current = w.Config.ColorOf(key);
        bool auto = current == "auto";
        refs.Auto.Tag = auto ? "active" : null;
        AutomationProperties.SetItemStatus(refs.Auto, auto ? Loc.T("Selezionato") : "");
        foreach (var (hex, ring) in refs.Rings)
        {
            bool selected = !auto && string.Equals(hex, current, StringComparison.OrdinalIgnoreCase);
            ring.BorderBrush = selected ? Res("Accent") : Brushes.Transparent;
            if (refs.Swatches.TryGetValue(hex, out var chip))
                AutomationProperties.SetItemStatus(chip, selected ? Loc.T("Selezionato") : "");
        }
        refs.HexBox.Tag = null;
        refs.Error.Text = "";
        refs.Error.Visibility = Visibility.Collapsed;
        refs.HexBox.Text = auto ? "auto" : current;
    }

    // ------------------------------------------------------------------ comportamento

    private void BuildWidgetBehavior(WidgetWindow w)
    {
        var c = w.Config;
        SubTitle("Comportamento");
        _page.Children.Add(Card("\uE840", "Sempre in primo piano", "Resta sopra le altre finestre.",
            Switch(() => c.Topmost, v => { c.Topmost = v; ApplyWidgetLive(w); },
                "Sempre in primo piano", "toggle-topmost", "Resta sopra le altre finestre.")));
        _page.Children.Add(Card("\uE8A7", "Tieni sul desktop", "Resta visibile anche quando premi Win+D.",
            Switch(() => c.KeepOnDesktop, v => { c.KeepOnDesktop = v; ApplyWidgetLive(w); },
                "Tieni sul desktop", "toggle-desktop", "Resta visibile anche quando premi Win+D. Se Explorer si riavvia, riapri il widget.")));
        _page.Children.Add(Card("\uE72E", "Blocca posizione", "Impedisce spostamento e ridimensionamento.",
            Switch(() => c.Locked, v => { c.Locked = v; ApplyWidgetLive(w); },
                "Blocca posizione", "toggle-locked", "Impedisce spostamento e ridimensionamento.")));
        _page.Children.Add(Card("\uE8F4", "HUD: clic attraverso", "Il widget non riceve più i clic (Ctrl+Alt+H per uscire).",
            Switch(() => c.ClickThrough, v =>
            {
                _mutating++;
                try { w.SetClickThrough(v); }
                catch (Exception ex) { ReportError(Loc.T("Impossibile modificare la modalità HUD"), ex); }
                finally { _mutating--; }
            }, "HUD: clic attraverso", "toggle-clickthrough", "Il widget non riceve più i clic (Ctrl+Alt+H per uscire).")));
        _page.Children.Add(Card("\uE950", "Rendering CPU", "Soluzione se compare l'overlay FPS di NVIDIA.",
            Switch(() => c.SoftwareRender, v =>
            {
                c.SoftwareRender = v;
                ApplyWidgetLive(w);
                try { _app.ApplyRenderMode(v); }
                catch (Exception ex) { ReportError(Loc.T("Impossibile cambiare la modalità di rendering"), ex); }
            }, "Rendering CPU", "toggle-software-render", "Soluzione se compare l'overlay FPS di NVIDIA.")));

        _page.Children.Add(BuildMonitorCard(w));
    }

    private Border BuildMonitorCard(WidgetWindow w)
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        WF.Screen[] screens;
        try { screens = WF.Screen.AllScreens; }
        catch { screens = Array.Empty<WF.Screen>(); }
        string current = CurrentMonitor(w);
        for (int i = 0; i < screens.Length; i++)
        {
            var screen = screens[i];
            string device = screen.DeviceName;
            bool active = string.Equals(device, current, StringComparison.OrdinalIgnoreCase);
            string label = device + (screen.Primary ? "  ★" : "");
            string tip = $"Monitor {i + 1} · {screen.Bounds.Width}×{screen.Bounds.Height}" + (screen.Primary ? " · principale" : "");
            var button = ChoiceButton(label, active, () =>
            {
                try { w.MoveToMonitor(device); }
                catch (Exception ex) { ReportError(Loc.T("Impossibile spostare il widget sul monitor"), ex); }
                UpdateMonitorButtons(w);
            }, Loc.T("Sposta sul monitor") + " " + device + (screen.Primary ? " (" + Loc.T("principale") + ")" : ""), "monitor-" + i, tip);
            button.Margin = new Thickness(0, 0, 8, 6);
            _monitorButtons.Add((device, button));
            wrap.Children.Add(button);
        }
        if (screens.Length == 0)
        {
            wrap.Children.Add(new TextBlock
            {
                Text = Loc.T("Nessun monitor rilevato."),
                Style = (Style)Resources["HubCardDesc"],
                Margin = new Thickness(0, 0, 0, 6),
            });
        }
        return CardStack("\uE7F4", "Monitor", "Su quale schermo posizionarlo.", wrap, automationId: "monitor-card");
    }

    private static string CurrentMonitor(WidgetWindow w)
    {
        string? saved = w.Config.Monitor;
        if (!string.IsNullOrWhiteSpace(saved)) return saved;
        try { return WF.Screen.PrimaryScreen?.DeviceName ?? ""; }
        catch { return ""; }
    }

    private void UpdateMonitorButtons(WidgetWindow w)
    {
        string current = CurrentMonitor(w);
        foreach (var (device, button) in _monitorButtons)
        {
            bool active = string.Equals(device, current, StringComparison.OrdinalIgnoreCase);
            button.Tag = active ? "active" : null;
            AutomationProperties.SetItemStatus(button, active ? Loc.T("Selezionato") : "");
        }
    }
}
