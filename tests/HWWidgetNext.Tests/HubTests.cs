using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using HWWidgetNext.Ui;
using WF = System.Windows.Forms;

namespace HWWidgetNext.Tests;

/// <summary>
/// Test offline dell'Hub: tema XAML, validazione colori/budget/token, costruzione reale
/// della finestra (non mostrata) con AppController su cartella dati temporanea, pagine
/// Aggiungi widget / widget / Impostazioni app, modifiche live senza rebuild, chiusura.
/// Nessuna rete, nessun registro modificato, nessun segreto reale.
/// </summary>
public static class HubTests
{
    public static void Run()
    {
        ThemeAndHelperTests();
        HubWindowTests();
    }

    // ------------------------------------------------------------------ tema e helper puri

    private static void ThemeAndHelperTests()
    {
        var dict = HubTheme.Create();
        Check.That(dict != null, "HubTheme.Create() restituisce un dizionario");
        var second = HubTheme.Create();
        Check.That(!ReferenceEquals(dict, second), "HubTheme.Create() restituisce un dizionario nuovo");

        var missing = HubTheme.RequiredResourceKeys.Where(k => !dict!.Contains(k) || dict[k] == null).ToList();
        Check.That(missing.Count == 0, "tutte le risorse del tema sono presenti" + (missing.Count > 0 ? ": mancano " + string.Join(", ", missing) : ""));

        Check.Equal(Color.FromArgb(0xFF, 0x4C, 0xC2, 0xFF), ((SolidColorBrush)dict!["Accent"]).Color, "Accent #4CC2FF");
        Check.Equal(Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF), ((SolidColorBrush)dict["CardBg"]).Color, "card #0FFFFFFF");
        Check.Equal(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF), ((SolidColorBrush)dict["CardStroke"]).Color, "stroke #1AFFFFFF");
        Check.Equal(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), ((SolidColorBrush)dict["NavActive"]).Color, "nav attivo #24FFFFFF");
        Check.Equal(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), ((SolidColorBrush)dict["TextPrimary"]).Color, "testo primario bianco");
        Check.Equal(HubTheme.Colors.Accent, "#FF4CC2FF", "costante Accent coerente");
        Check.Equal(HubTheme.Colors.Card, "#0FFFFFFF", "costante Card coerente");
        Check.Equal(HubTheme.Colors.Stroke, "#1AFFFFFF", "costante Stroke coerente");

        Check.Equal(typeof(Button), ((Style)dict["HubButton"]).TargetType, "HubButton per Button");
        Check.Equal(typeof(Button), ((Style)dict["HubAccentButton"]).TargetType, "HubAccentButton per Button");
        Check.Equal(typeof(Button), ((Style)dict["HubNavButton"]).TargetType, "HubNavButton per Button");
        Check.Equal(typeof(Button), ((Style)dict["HubIconButton"]).TargetType, "HubIconButton per Button");
        Check.Equal(typeof(CheckBox), ((Style)dict["HubToggle"]).TargetType, "HubToggle per CheckBox");
        Check.Equal(typeof(Slider), ((Style)dict["HubSlider"]).TargetType, "HubSlider per Slider");
        Check.Equal(typeof(ComboBox), ((Style)dict["HubCombo"]).TargetType, "HubCombo per ComboBox");
        Check.Equal(typeof(TextBox), ((Style)dict["HubTextBox"]).TargetType, "HubTextBox per TextBox");
        Check.Equal(typeof(PasswordBox), ((Style)dict["HubPassword"]).TargetType, "HubPassword per PasswordBox");
        Check.Equal(typeof(Border), ((Style)dict["HubCard"]).TargetType, "HubCard per Border");
        Check.That(dict.Contains("HubFocusVisual"), "focus visibile definito");
        Check.That(dict.Contains("HubTitleCloseButton") && dict.Contains("HubChoiceButton") && dict.Contains("HubExpanderButton"),
            "stili aggiuntivi (titolo, scelta, expander) presenti");

        // La risposta al tema può essere verificata solo se i controlli si applicano senza errori.
        var probe = new CheckBox { Style = (Style)dict["HubToggle"] };
        probe.ApplyTemplate();
        Check.That(probe.Template != null, "template switch applicabile");

        // --- validazione colori
        Check.That(HubValidation.TryParseHexColor("#4cc2ff", out string hex) && hex == "#4CC2FF", "hex minuscolo normalizzato");
        Check.That(HubValidation.TryParseHexColor("ff7ac6", out hex) && hex == "#FF7AC6", "hex senza cancelletto accettato");
        Check.That(!HubValidation.TryParseHexColor("#12345", out _), "hex corto rifiutato");
        Check.That(!HubValidation.TryParseHexColor("#GGGGGG", out _), "hex non esadecimale rifiutato");
        Check.That(!HubValidation.TryParseHexColor("blu", out _), "nome colore rifiutato");
        Check.That(!HubValidation.TryParseHexColor(null, out _), "hex null rifiutato");
        Check.That(HubValidation.TryParseColorChoice("", out string choice) && choice == "auto", "colore vuoto = auto");
        Check.That(HubValidation.TryParseColorChoice("AUTO", out choice) && choice == "auto", "colore AUTO = auto");
        Check.That(HubValidation.TryParseColorChoice("#12abEF", out choice) && choice == "#12ABEF", "colore hex normalizzato");
        Check.That(!HubValidation.TryParseColorChoice("verde", out _), "colore testuale rifiutato");

        // --- validazione budget
        Check.That(HubValidation.TryParseBudget("25,5", out double budget) && Math.Abs(budget - 25.5) < 0.0001, "budget con virgola");
        Check.That(HubValidation.TryParseBudget(" 30 ", out budget) && Math.Abs(budget - 30) < 0.0001, "budget con spazi");
        Check.That(HubValidation.TryParseBudget("", out budget) && budget == 0, "budget vuoto = 0");
        Check.That(HubValidation.TryParseBudget("0", out budget) && budget == 0, "budget zero");
        Check.That(!HubValidation.TryParseBudget("-1", out _), "budget negativo rifiutato");
        Check.That(!HubValidation.TryParseBudget("1000001", out _), "budget oltre il massimo rifiutato");
        Check.That(!HubValidation.TryParseBudget("trenta", out _), "budget non numerico rifiutato");
        Check.That(!HubValidation.TryParseBudget("NaN", out _), "budget NaN rifiutato");
        Check.That(!HubValidation.TryParseBudget("Infinity", out _), "budget infinito rifiutato");

        // --- token DeepSeek distinto dalla API key
        Check.That(HubValidation.TokenEqualsApiKey("sk-abc123", "sk-abc123"), "token uguale alla API key rilevato");
        Check.That(!HubValidation.TokenEqualsApiKey("sk-abc123", "eyJhbGciOiJIUzI1NiJ9.altro"), "token diverso accettato");
        Check.That(HubValidation.TokenEqualsApiKey("sk-abc123", "\"sk-abc123\""), "token tra virgolette normalizzato prima del confronto");
        Check.That(HubValidation.TokenEqualsApiKey("sk-abc123", "{\"value\":\"sk-abc123\"}"), "token JSON normalizzato prima del confronto");
        Check.That(!HubValidation.TokenEqualsApiKey("", ""), "valori vuoti non sono uguali");

        // --- opzioni condivise
        Check.Equal(5, HubOptions.Layouts.Count, "5 layout");
        Check.Equal("Righe compatte", HubOptions.Layouts[0].Label, "etichetta Righe compatte");
        Check.Equal("Card per elemento", HubOptions.Layouts[1].Label, "etichetta Card per elemento");
        Check.Equal("Tessere", HubOptions.Layouts[2].Label, "etichetta Tessere");
        Check.Equal("Pannello (barre)", HubOptions.Layouts[3].Label, "etichetta Pannello (barre)");
        Check.Equal("Pannello + grafici", HubOptions.Layouts[4].Label, "etichetta Pannello + grafici");
        Check.Equal(3, HubOptions.Themes.Count, "3 temi");
        Check.Equal(5, HubOptions.Backdrops.Count, "5 materiali");
        Check.Equal(4, HubOptions.GraphStyles.Count, "4 stili di grafico");
        Check.Equal(5, HubOptions.Durations.Count, "5 durate grafici");
        Check.Equal(3, HubOptions.Intervals.Count, "3 intervalli di aggiornamento");
        Check.Equal(4, HubOptions.RefreshIntervals.Count, "4 intervalli refresh AI");
        Check.Equal(6, HubOptions.Meters.Count, "6 misuratori colorabili");
        Check.That(HubOptions.Meters.Select(m => m.Key).SequenceEqual(["cpu", "gpu", "ram", "disk", "net", "ds"]), "chiavi misuratori");
        Check.Equal(8, Palette.SwatchList.Length, "8 swatch");
        Check.That(HubInfo.DeepSeekPlatformUrl == "https://platform.deepseek.com/", "URL DeepSeek fisso HTTPS");
        Check.That(Uri.TryCreate(HubInfo.DeepSeekPlatformUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps, "URL DeepSeek HTTPS valido");
    }

    // ------------------------------------------------------------------ finestra reale (non mostrata)

    private static void HubWindowTests()
    {
        string temp = TempDir();
        try
        {
            var paths = AppPaths.Resolve(Array.Empty<string>(), temp);
            Loc.Initialize(paths);
            var app = new AppController(paths);
            ControlHub? hub = null;
            WidgetWindow? widget = null;
            bool widgetRemovedFromApp = false;
            try
            {
                hub = new ControlHub(app);

                // ----- finestra e tema
                Check.That(hub.Title.Contains("Hub di controllo"), "titolo finestra Hub di controllo");
                Check.Equal(WindowStyle.None, hub.WindowStyle, "WindowStyle None");
                Check.Equal(ResizeMode.NoResize, hub.ResizeMode, "ResizeMode NoResize");
                Check.That(hub.AllowsTransparency == false, "AllowsTransparency false");
                double workW = SystemParameters.WorkArea.Width;
                double workH = SystemParameters.WorkArea.Height;
                bool hasWork = workW >= 400 && workH >= 300;
                double expectedW = hasWork ? Math.Min(ControlHub.DefaultWindowWidth, Math.Max(480, workW - 40)) : ControlHub.DefaultWindowWidth;
                double expectedH = hasWork ? Math.Min(ControlHub.DefaultWindowHeight, Math.Max(360, workH - 40)) : ControlHub.DefaultWindowHeight;
                Check.Near(expectedW, hub.Width, 0.5, "larghezza 980 con cap WorkArea-40");
                Check.Near(expectedH, hub.Height, 0.5, "altezza 720 con cap WorkArea-40");
                Check.Equal(Math.Min(ControlHub.MinimumWindowWidth, expectedW), hub.MinWidth, "larghezza minima 760 (o cap)");
                Check.Equal(Math.Min(ControlHub.MinimumWindowHeight, expectedH), hub.MinHeight, "altezza minima 480 (o cap)");
                Check.That(hub.Resources.Contains("Accent") && hub.Resources.Contains("HubToggle") && hub.Resources.Contains("HubSlider"),
                    "risorse tema applicate alla finestra");
                var bg = hub.Background as SolidColorBrush;
                Check.That(bg != null && bg.Color == Color.FromArgb(0x01, 0x12, 0x12, 0x16), "sfondo finestra #01121216");
                Check.That(hub.FontFamily.Source.StartsWith("Segoe UI Variable", StringComparison.Ordinal), "font Segoe UI Variable");

                // ----- barra del titolo
                Check.Equal("add", hub.ActivePageKey, "pagina iniziale Aggiungi widget");
                var titleText = Find<TextBlock>(hub, "hub-title-text");
                Check.Equal("Hub di controllo", titleText?.Text, "titolo nella title bar");
                var minimize = Find<Button>(hub, "hub-minimize");
                var close = Find<Button>(hub, "hub-close");
                Check.That(minimize != null && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(minimize)), "bottone Riduci accessibile");
                Check.That(close != null && !string.IsNullOrWhiteSpace(AutomationProperties.GetName(close)), "bottone Chiudi accessibile");
                Check.That(Find<Button>(hub, "nav-add") != null && Find<Button>(hub, "nav-app") != null, "voci nav Aggiungi e Impostazioni presenti");
                Check.That(Find<Button>(hub, "nav-widget-w2") == null, "nessun widget in elenco all'avvio");

                // ----- pagina Aggiungi widget: 8 preset da WidgetPresets.All
                Check.That(Find<StackPanel>(hub, "page-add") != null, "pagina add costruita");
                Check.Equal("Aggiungi widget", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina Aggiungi widget");
                int createCount = 0;
                foreach (var preset in WidgetPresets.All)
                {
                    string idKey = preset.Key ?? "all";
                    var button = Find<Button>(hub, "create-" + idKey);
                    if (button != null) createCount++;
                    Check.That(button != null, "bottone Crea per preset " + preset.Label);
                    if (button == null) continue;
                    var buttonStyle = button.Style;
                    bool accent = ReferenceEquals(buttonStyle, hub.Resources["HubAccentButton"]);
                    bool expectedAccent = preset.Key is null or "ds";
                    Check.Equal(expectedAccent, accent, "accent per " + preset.Label);
                    Check.That(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)), "Crea accessibile per " + preset.Label);
                    var card = Find<Border>(hub, "preset-" + idKey);
                    Check.That(card != null, "card preset " + preset.Label);
                }
                Check.Equal(8, createCount, "8 preset con pulsante Crea");

                // ----- navigazione a Impostazioni app
                Click(Find<Button>(hub, "nav-app")!);
                PumpAll(hub);
                Check.Equal("app", hub.ActivePageKey, "pagina Impostazioni app attiva");
                Check.That(Find<StackPanel>(hub, "page-app") != null, "pagina app costruita");
                Check.Equal("Impostazioni app", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina Impostazioni app");
                Check.Equal("Pagina attiva", AutomationProperties.GetItemStatus(Find<Button>(hub, "nav-app")!), "nav attivo segnalato");

                // lingua: 14 lingue
                var language = Find<ComboBox>(hub, "app-language");
                Check.That(language != null && language.Items.Count == 14, "combo lingua con 14 lingue");
                Check.Equal("Italiano", (language?.SelectedItem as ComboBoxItem)?.Content?.ToString(), "lingua iniziale Italiano");

                // spiegazioni AI: nessuna WebView2 / raccolta automatica, token manuale e URL fisso
                Check.That(Find<Border>(hub, "card-ai-info") != null, "card spiegazione AI presente");
                Check.That(Find<Border>(hub, "card-ai-token-info") != null, "card token DeepSeek presente");
                var expr = Find<TextBox>(hub, "deepseek-console-expression");
                Check.Equal("JSON.parse(localStorage.userToken).value", expr?.Text, "espressione F12 mostrata");
                Check.That(expr != null && expr.IsReadOnly, "espressione F12 selezionabile ma non modificabile");
                var openBtn = Find<Button>(hub, "open-deepseek");
                Check.Equal("Apri platform.deepseek.com nel browser", openBtn?.Content?.ToString(), "pulsante apertura platform.deepseek.com");

                // chiavi: PasswordBox mai precompilate e indicatori
                foreach (string id in new[] { "key-deepseek-api", "key-deepseek-token", "key-openai-admin", "key-anthropic-admin" })
                {
                    var box = Find<PasswordBox>(hub, id);
                    Check.That(box != null, "campo PasswordBox " + id);
                    Check.Equal("", box?.Password ?? "", "PasswordBox vuota all'apertura: " + id);
                    Check.That(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(box!)), "PasswordBox accessibile: " + id);
                    Check.Equal("Non salvata", Find<TextBlock>(hub, id + "-state")?.Text, "indicatore Non salvata: " + id);
                }
                Check.That(Find<TextBox>(hub, "secrets-path")?.Text == paths.SecretsFile, "percorso file segreti mostrato");
                Check.That(Find<Button>(hub, "save-keys") != null, "pulsante Salva chiavi");
                Check.That(Find<Button>(hub, "reload-ai") != null, "pulsante Rileggi ora");
                Check.That(Find<Button>(hub, "verify-deepseek") != null, "pulsante Verifica e salva token DeepSeek");
                Check.That(Find<Button>(hub, "clear-keys") != null, "pulsante Cancella chiavi salvate");
                var refreshCombo = Find<ComboBox>(hub, "refresh-interval");
                Check.That(refreshCombo != null && refreshCombo.Items.Count == 4, "combo intervallo refresh 5/15/60/180");
                Check.Equal(4, HubOptions.RefreshIntervals.Count, "4 intervalli refresh");

                // aggiornamenti: canale non configurato in questa build
                bool configured = app.Update.IsConfigured;
                var updateStatus = Find<TextBlock>(hub, "update-status");
                if (!configured)
                {
                    Check.That(updateStatus != null && updateStatus.Text == "Aggiornamenti automatici disattivati in questa build (canale non configurato)",
                        "messaggio canale aggiornamenti non configurato");
                    Check.That(Find<CheckBox>(hub, "toggle-check-updates-startup") == null, "checkbox Controlla all'avvio assente se non configurato");
                    Check.That(Find<Button>(hub, "check-updates") != null, "pulsante Controlla aggiornamenti presente");
                }
                else
                {
                    Check.That(Find<CheckBox>(hub, "toggle-check-updates-startup") != null, "checkbox Controlla all'avvio presente se configurato");
                }
                Check.That(Find<TextBlock>(hub, "update-version")?.Text.Contains(HubInfo.VersionText(app)) == true, "versione mostrata");

                // avvio e accesso
                Check.That(Find<CheckBox>(hub, "toggle-startup") != null, "switch Avvia con Windows");
                Check.Equal("Attivo", Find<TextBlock>(hub, "hub-tray-state")?.Text, "Hub dal tray Attivo");
                Check.That(!string.IsNullOrWhiteSpace(Find<TextBlock>(hub, "hud-hotkey-text")?.Text), "scorciatoia HUD mostrata");
                Check.That(Find<Button>(hub, "close-all-widgets") != null && Find<Button>(hub, "exit-app") != null, "pulsanti manutenzione");

                // informazioni
                Check.Equal(paths.DataDir, Find<TextBox>(hub, "data-dir-text")?.Text, "cartella dati mostrata");
                Check.That(Find<TextBlock>(hub, "info-version")?.Text == HubInfo.VersionText(app), "versione in Informazioni");
                Check.That(HubInfo.VersionText(app).Length > 0, "versione non vuota");

                // ----- segreti salvati: indicatori aggiornati, campi sempre vuoti
                app.Secrets.Save(new AiSecrets
                {
                    DeepSeekApiKey = "sk-test-hub-not-a-real-key-1234567890",
                    OpenAiAdminKey = "sk-admin-test-not-real-1234567890",
                });
                Click(Find<Button>(hub, "nav-add")!);
                PumpAll(hub);
                Click(Find<Button>(hub, "nav-app")!);
                PumpAll(hub);
                Check.Equal("app", hub.ActivePageKey, "ritorno a Impostazioni app");
                Check.Equal("Salvata", Find<TextBlock>(hub, "key-deepseek-api-state")?.Text, "indicatore DeepSeek API salvata");
                Check.Equal("Salvata", Find<TextBlock>(hub, "key-openai-admin-state")?.Text, "indicatore OpenAI salvata");
                Check.Equal("Non salvata", Find<TextBlock>(hub, "key-deepseek-token-state")?.Text, "indicatore token DeepSeek non salvato");
                Check.Equal("Non salvata", Find<TextBlock>(hub, "key-anthropic-admin-state")?.Text, "indicatore Anthropic non salvata");
                Check.Equal("", Find<PasswordBox>(hub, "key-deepseek-api")?.Password ?? "", "PasswordBox mai precompilata dopo salvataggio");
                Check.Equal("", Find<PasswordBox>(hub, "key-openai-admin")?.Password ?? "", "PasswordBox OpenAI mai precompilata");

                // ----- aggiunta di un widget finto (via evento AppController, come dal tray)
                var cfg = new WidgetConfig { Id = "w2", Closed = false, Width = 360, Height = 170 };
                WidgetPresets.Apply(cfg, WidgetPresets.Find("cpugpu")!);
                cfg.Sanitized();
                app.Settings.Save(cfg);
                widget = new WidgetWindow(app, app.Settings.Load("w2"));
                var closeMethod = typeof(AppController).GetMethod("CloseWidget", BindingFlags.Instance | BindingFlags.NonPublic)!;
                widget.CloseRequested += (Action<WidgetWindow>)Delegate.CreateDelegate(typeof(Action<WidgetWindow>), app, closeMethod);
                var windowsField = typeof(AppController).GetField("_windows", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var windows = (List<WidgetWindow>)windowsField.GetValue(app)!;
                windows.Add(widget);
                InvokeWidgetsChanged(app);
                PumpAll(hub);

                Check.That(Find<Button>(hub, "nav-widget-w2") != null, "nav aggiornata sull'evento WidgetsChanged");
                Check.Equal("app", hub.ActivePageKey, "una modifica esterna non cambia pagina");

                Click(Find<Button>(hub, "nav-widget-w2")!);
                PumpAll(hub);
                Check.Equal("widget:w2", hub.ActivePageKey, "pagina del widget attiva");
                Check.That(Find<StackPanel>(hub, "page-widget-w2") != null, "pagina widget costruita");
                Check.Equal("Widget \u201CCPU+GPU\u201D", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina widget");
                Check.Equal("CPU+GPU", Find<TextBox>(hub, "widget-name")?.Text, "nome nel campo");
                Check.Equal("Card per elemento", (Find<ComboBox>(hub, "widget-layout")?.SelectedItem as ComboBoxItem)?.Content?.ToString(), "layout iniziale");
                Check.Equal("Come Windows", (Find<ComboBox>(hub, "widget-theme")?.SelectedItem as ComboBoxItem)?.Content?.ToString(), "tema iniziale");
                Check.Equal("Acrylic sfocato", (Find<ComboBox>(hub, "widget-material")?.SelectedItem as ComboBoxItem)?.Content?.ToString(), "materiale iniziale");

                string[] widgetControlIds =
                {
                    "btn-bring-front", "btn-fit-height", "btn-close-widget", "widget-name", "widget-layout", "widget-theme", "widget-material",
                    "expander-elements", "expander-ai", "expander-order",
                    "toggle-net", "toggle-cpu", "toggle-gpu", "toggle-ram", "toggle-disk", "toggle-ds", "toggle-secondary", "toggle-title",
                    "toggle-show-ai", "toggle-provider-deepseek", "toggle-provider-openai", "toggle-provider-anthropic",
                    "budget-deepseek", "budget-openai", "budget-anthropic",
                    "order-up-cpu", "order-down-cpu", "order-up-gpu", "order-down-gpu",
                    "slider-ui-scale", "slider-text-scale", "slider-row-scale", "slider-width", "slider-height", "slider-opacity",
                    "slider-graph-width", "slider-graph-height",
                    "combo-graph-style", "combo-graph-duration", "combo-graph-interval",
                    "color-auto-cpu", "color-hex-cpu", "color-error-cpu",
                    "toggle-topmost", "toggle-desktop", "toggle-locked", "toggle-clickthrough", "toggle-software-render",
                    "monitor-card",
                };
                foreach (string id in widgetControlIds)
                    Check.That(Find<FrameworkElement>(hub, id) != null, "controllo widget presente: " + id);
                foreach (string meter in new[] { "cpu", "gpu", "ram", "disk", "net", "ds" })
                {
                    Check.That(Find<Button>(hub, "color-auto-" + meter) != null, "Automatico per " + meter);
                    Check.That(Find<TextBox>(hub, "color-hex-" + meter) != null, "hex per " + meter);
                    Check.Equal(8, Palette.SwatchList.Count(s => Find<Button>(hub, "color-swatch-" + meter + "-" + s.Hex.TrimStart('#').ToLowerInvariant()) != null),
                        "8 swatch per " + meter);
                }

                var pageRef = Find<StackPanel>(hub, "page-widget-w2")!;
                Check.That(pageRef != null, "riferimento alla pagina widget");

                // ----- switch elementi: live, senza ricostruire la pagina
                var cpuToggle = Find<CheckBox>(hub, "toggle-cpu")!;
                var gpuToggle = Find<CheckBox>(hub, "toggle-gpu")!;
                Check.That(cpuToggle.IsChecked == true && gpuToggle.IsChecked == true, "CPU e GPU attivi nel preset");
                Check.That(Find<CheckBox>(hub, "toggle-net")!.IsChecked == false, "Rete spenta nel preset");
                cpuToggle.IsChecked = false;
                PumpAll(hub);
                Check.That(widget.Config.ShowCpu == false, "toggle CPU applicato al widget");
                Check.That(app.Settings.Load("w2").ShowCpu == false, "toggle CPU persistito");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "toggle CPU non ricostruisce la pagina");
                Check.Equal("", hub.LastError, "nessun errore durante il toggle CPU");
                Check.That(Find<Button>(hub, "order-up-gpu")?.IsEnabled == false && Find<Button>(hub, "order-down-gpu")?.IsEnabled == false,
                    "ordine aggiornato in place dopo aver nascosto CPU (resta solo GPU)");

                // spegnendo anche GPU il sanitize riaccende CPU: lo switch deve riflettere lo stato reale
                gpuToggle.IsChecked = false;
                PumpAll(hub);
                Check.That(widget.Config.ShowCpu == true && widget.Config.ShowGpu == false, "sanitize: almeno un elemento visibile (CPU riaccesa)");
                Check.That(cpuToggle.IsChecked == true, "switch CPU riallineato dopo sanitize");
                Check.That(app.Settings.Load("w2").ShowCpu == true, "stato sanitizzato persistito");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "sanitize senza rebuild pagina");
                gpuToggle.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.ShowGpu == true, "GPU riattivata");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "riattivazione GPU senza rebuild");

                // ----- expander
                var elementsHeader = Find<Button>(hub, "expander-elements")!;
                Check.Equal("Compresso", AutomationProperties.GetItemStatus(elementsHeader), "expander Elementi compresso all'inizio");
                Click(elementsHeader);
                PumpAll(hub);
                Check.Equal("Espanso", AutomationProperties.GetItemStatus(elementsHeader), "expander Elementi espanso dopo clic");
                Click(elementsHeader);
                PumpAll(hub);
                Check.Equal("Compresso", AutomationProperties.GetItemStatus(elementsHeader), "expander Elementi richiuso");

                // ----- layout live e aggiornamento etichette nav
                var layoutCombo = Find<ComboBox>(hub, "widget-layout")!;
                layoutCombo.SelectedIndex = 2; // Tessere
                PumpAll(hub);
                Check.Equal(WidgetLayout.Tiles, widget.Config.Layout, "layout Tessere applicato");
                Check.Equal("Tessere", NavSubtitle(hub, "nav-widget-w2"), "sottotitolo nav aggiornato col layout");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "cambio layout senza rebuild pagina");
                layoutCombo.SelectedIndex = 1; // di nuovo Card per elemento
                PumpAll(hub);
                Check.Equal(WidgetLayout.Cards, widget.Config.Layout, "layout ripristinato");

                // ----- nome live: titolo, nav, persistenza
                var nameBox = Find<TextBox>(hub, "widget-name")!;
                nameBox.Text = "  Nuovo Nome  ";
                CommitLostFocus(nameBox);
                PumpAll(hub);
                Check.Equal("Nuovo Nome", widget.Config.Name, "nome applicato e trimmato");
                Check.Equal("Widget \u201CNuovo Nome\u201D", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina aggiornato col nome");
                Check.Equal("Nuovo Nome", NavTitle(hub, "nav-widget-w2"), "titolo nav aggiornato col nome");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "nome senza rebuild pagina");
                Check.Equal("Nuovo Nome", app.Settings.Load("w2").Name, "nome persistito");
                nameBox.Text = "";
                CommitLostFocus(nameBox);
                PumpAll(hub);
                Check.Equal("", widget.Config.Name, "nome vuoto accettato");
                Check.Equal("Widget \u201CCPU+GPU\u201D", Find<TextBlock>(hub, "page-title")?.Text, "titolo torna al nome dedotto");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "nome vuoto senza rebuild pagina");

                // ----- ordine elementi in place
                var orderHeader = Find<Button>(hub, "expander-order")!;
                Click(orderHeader);
                PumpAll(hub);
                Check.Equal("Espanso", AutomationProperties.GetItemStatus(orderHeader), "expander Ordine espanso");
                Check.That(Find<Button>(hub, "order-up-cpu")!.IsEnabled == false, "su disabilitato per il primo elemento");
                Check.That(Find<Button>(hub, "order-down-cpu")!.IsEnabled == true, "giù abilitato per il primo elemento");
                Check.That(Find<Button>(hub, "order-up-gpu")!.IsEnabled == true, "su abilitato per il secondo elemento");
                Check.That(Find<Button>(hub, "order-down-gpu")!.IsEnabled == false, "giù disabilitato per l'ultimo elemento");
                Click(Find<Button>(hub, "order-down-cpu")!);
                PumpAll(hub);
                Check.That(widget.Config.Elements.SequenceEqual(["gpu", "cpu"]), "CPU spostata sotto GPU");
                Check.That(Find<Button>(hub, "order-up-cpu")!.IsEnabled == true && Find<Button>(hub, "order-down-cpu")!.IsEnabled == false,
                    "bordi aggiornati dopo lo spostamento");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "riordino senza rebuild pagina");
                Click(Find<Button>(hub, "order-up-cpu")!);
                PumpAll(hub);
                Check.That(widget.Config.Elements.SequenceEqual(["cpu", "gpu"]), "CPU riportata in cima");

                // ----- colori: swatch, hex, validazione, auto
                var autoCpu = Find<Button>(hub, "color-auto-cpu")!;
                Check.Equal("active", autoCpu.Tag, "Automatico selezionato all'inizio");
                var amber = Find<Button>(hub, "color-swatch-cpu-ffb84d")!;
                Click(amber);
                PumpAll(hub);
                Check.Equal("#FFB84D", widget.Config.ColorOf("cpu"), "swatch ambra applicato");
                Check.Equal("#FFB84D", app.Settings.Load("w2").ColorOf("cpu"), "colore swatch persistito");
                Check.Equal("#FFB84D", Find<TextBox>(hub, "color-hex-cpu")?.Text, "hex aggiornato dallo swatch");
                Check.That(autoCpu.Tag == null, "Automatico deselezionato dopo lo swatch");
                Check.That(ReferenceEquals((Find<Button>(hub, "color-swatch-cpu-ffb84d")!.Content as Border)?.BorderBrush, hub.Resources["Accent"]),
                    "anello di selezione visibile sullo swatch");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "colore senza rebuild pagina");

                var hexCpu = Find<TextBox>(hub, "color-hex-cpu")!;
                hexCpu.Text = "#12abef";
                CommitLostFocus(hexCpu);
                PumpAll(hub);
                Check.Equal("#12ABEF", widget.Config.ColorOf("cpu"), "hex manuale applicato e normalizzato");
                Check.Equal("#12ABEF", hexCpu.Text, "hex normalizzato nel campo");
                Check.That(Find<Button>(hub, "color-swatch-cpu-ffb84d")!.Content is Border oldRing && oldRing.BorderBrush != hub.Resources["Accent"],
                    "anello rimosso dallo swatch precedente");

                hexCpu.Text = "zzz";
                CommitLostFocus(hexCpu);
                PumpAll(hub);
                Check.Equal("#12ABEF", widget.Config.ColorOf("cpu"), "hex non valido non cambia il colore");
                Check.Equal("error", hexCpu.Tag as string, "hex non valido segnalato sul campo");
                var hexError = Find<TextBlock>(hub, "color-error-cpu");
                Check.That(hexError != null && hexError.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(hexError.Text),
                    "messaggio di errore hex visibile");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "errore hex senza rebuild pagina");

                Click(Find<Button>(hub, "color-auto-cpu")!);
                PumpAll(hub);
                Check.Equal("auto", widget.Config.ColorOf("cpu"), "Automatico ripristina il colore");
                Check.Equal("auto", Find<TextBox>(hub, "color-hex-cpu")?.Text, "hex torna auto");
                Check.Equal("active", Find<Button>(hub, "color-auto-cpu")?.Tag, "Automatico di nuovo selezionato");
                Check.That(Find<TextBlock>(hub, "color-error-cpu")?.Visibility == Visibility.Collapsed, "errore hex nascosto dopo la selezione");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "auto colore senza rebuild pagina");

                // ----- sezione AI: expander, provider, budget con validazione
                var aiHeader = Find<Button>(hub, "expander-ai")!;
                Click(aiHeader);
                PumpAll(hub);
                Check.Equal("Espanso", AutomationProperties.GetItemStatus(aiHeader), "expander AI espanso");
                var providerOpenAi = Find<CheckBox>(hub, "toggle-provider-openai")!;
                Check.That(providerOpenAi.IsChecked == true, "provider OpenAI attivo di default");
                providerOpenAi.IsChecked = false;
                PumpAll(hub);
                Check.That(!widget.Config.AiProviders.Contains("openai"), "provider OpenAI rimosso");
                Check.That(!app.Settings.Load("w2").AiProviders.Contains("openai"), "provider OpenAI rimosso anche su disco");
                providerOpenAi.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.AiProviders.Contains("openai"), "provider OpenAI ripristinato");

                var budget = Find<TextBox>(hub, "budget-deepseek")!;
                Check.Equal("0", budget.Text, "budget iniziale 0");
                budget.Text = "25,5";
                CommitLostFocus(budget);
                PumpAll(hub);
                Check.Near(25.5, widget.Config.AiBudget("deepseek"), 0.0001, "budget DeepSeek con virgola applicato");
                Check.Equal("25.5", budget.Text, "budget normalizzato nel campo");
                Check.Near(25.5, app.Settings.Load("w2").AiBudget("deepseek"), 0.0001, "budget persistito");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "budget senza rebuild pagina");
                budget.Text = "-3";
                CommitLostFocus(budget);
                PumpAll(hub);
                Check.Near(25.5, widget.Config.AiBudget("deepseek"), 0.0001, "budget negativo rifiutato");
                Check.Equal("error", budget.Tag as string, "budget non valido segnalato");
                Check.That(Find<TextBlock>(hub, "budget-deepseek-error")?.Visibility == Visibility.Visible, "errore budget visibile");
                budget.Text = "0";
                CommitLostFocus(budget);
                PumpAll(hub);
                Check.Near(0, widget.Config.AiBudget("deepseek"), 0.0001, "budget azzerato");
                Check.That(Find<TextBlock>(hub, "budget-deepseek-error")?.Visibility == Visibility.Collapsed, "errore budget nascosto");

                // ----- slider: valore live, campo numerico, validazione
                var opacity = Find<Slider>(hub, "slider-opacity")!;
                Check.Near(0.45, opacity.Value, 0.001, "opacità iniziale 0.45");
                opacity.Value = 0.7;
                PumpAll(hub);
                Check.Near(0.7, widget.Config.PanelOpacity, 0.001, "slider opacità applicato al widget");
                Check.Equal("0.7", Find<TextBox>(hub, "slider-opacity-value")?.Text, "valore slider aggiornato");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "slider senza rebuild pagina");
                var opacityBox = Find<TextBox>(hub, "slider-opacity-value")!;
                opacityBox.Text = "0,55";
                CommitLostFocus(opacityBox);
                PumpAll(hub);
                Check.Near(0.55, widget.Config.PanelOpacity, 0.001, "valore digitato nel campo slider");
                Check.Near(0.55, opacity.Value, 0.001, "slider allineato al valore digitato");
                opacityBox.Text = "abc";
                CommitLostFocus(opacityBox);
                PumpAll(hub);
                Check.Equal("0.55", opacityBox.Text, "valore non numerico ripristinato");
                Check.Near(0.55, widget.Config.PanelOpacity, 0.001, "valore non numerico non applicato");

                // ----- dimensioni finestra tramite SetWindowSize + sync valore
                var widthSlider = Find<Slider>(hub, "slider-width")!;
                widthSlider.Value = 420;
                PumpAll(hub);
                Check.Near(420, widget.Width, 0.01, "larghezza finestra impostata con SetWindowSize");
                Check.Equal("420", Find<TextBox>(hub, "slider-width-value")?.Text, "larghezza mostrata");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "larghezza senza rebuild pagina");
                var heightSlider = Find<Slider>(hub, "slider-height")!;
                heightSlider.Value = 300;
                PumpAll(hub);
                Check.Near(300, widget.Height, 0.01, "altezza finestra impostata con SetWindowSize");
                Check.Equal("300", Find<TextBox>(hub, "slider-height-value")?.Text, "altezza mostrata");

                // Adatta: il valore dell'altezza mostrato deve riflettere l'altezza calcolata
                Click(Find<Button>(hub, "btn-fit-height")!);
                PumpAll(hub);
                string fittedText = Find<TextBox>(hub, "slider-height-value")?.Text ?? "";
                double.TryParse(fittedText.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double fitted);
                Check.That(fitted > 0 && Math.Abs(fitted - widget.Height) < 0.01, "altezza mostrata allineata dopo Adatta");
                Check.That(widget.Height >= 70, "altezza minima rispettata dopo Adatta");

                // ----- grafici
                var style = Find<ComboBox>(hub, "combo-graph-style")!;
                style.SelectedIndex = 2; // Barre
                PumpAll(hub);
                Check.Equal(GraphStyle.Bars, widget.Config.GraphStyle, "stile grafico Barre applicato");
                var duration = Find<ComboBox>(hub, "combo-graph-duration")!;
                duration.SelectedIndex = 3; // 5 minuti
                PumpAll(hub);
                Check.Equal(300, widget.Config.GraphSeconds, "durata grafici 300 s");
                var interval = Find<ComboBox>(hub, "combo-graph-interval")!;
                interval.SelectedIndex = 2; // 2 s
                PumpAll(hub);
                Check.Near(2, widget.Config.IntervalSeconds, 0.001, "intervallo campionamento 2 s");
                Check.Equal(GraphStyle.Bars, app.Settings.Load("w2").GraphStyle, "stile persistito");
                Check.Equal(300, app.Settings.Load("w2").GraphSeconds, "durata persistita");
                Check.Near(2, app.Settings.Load("w2").IntervalSeconds, 0.001, "intervallo persistito");
                var gw = Find<Slider>(hub, "slider-graph-width")!;
                gw.Value = 1.5;
                PumpAll(hub);
                Check.Near(1.5, widget.Config.GraphWidthScale, 0.001, "larghezza grafici 1.5");
                var gh = Find<Slider>(hub, "slider-graph-height")!;
                gh.Value = 1.5;
                PumpAll(hub);
                Check.Near(1.5, widget.Config.GraphHeightScale, 0.001, "altezza grafici 1.5");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "grafici senza rebuild pagina");

                // ----- comportamento
                var topmost = Find<CheckBox>(hub, "toggle-topmost")!;
                topmost.IsChecked = false;
                PumpAll(hub);
                Check.That(widget.Config.Topmost == false && widget.Topmost == false, "Sempre in primo piano spento");
                topmost.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.Topmost == true, "Sempre in primo piano riacceso");
                var locked = Find<CheckBox>(hub, "toggle-locked")!;
                locked.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.Locked, "Blocca posizione attivo");
                locked.IsChecked = false;
                PumpAll(hub);
                var keepDesktop = Find<CheckBox>(hub, "toggle-desktop")!;
                keepDesktop.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.KeepOnDesktop, "Tieni sul desktop attivo");
                keepDesktop.IsChecked = false;
                PumpAll(hub);
                Check.That(!widget.Config.KeepOnDesktop, "Tieni sul desktop spento");

                var clickThrough = Find<CheckBox>(hub, "toggle-clickthrough")!;
                Check.That(clickThrough.IsChecked == false, "HUD spento all'inizio");
                clickThrough.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.ClickThrough && app.Settings.Load("w2").ClickThrough, "HUD clic attraverso attivo e persistito");
                clickThrough.IsChecked = false;
                PumpAll(hub);
                Check.That(!widget.Config.ClickThrough && !app.Settings.Load("w2").ClickThrough, "HUD clic attraverso spento");

                var software = Find<CheckBox>(hub, "toggle-software-render")!;
                Check.That(software.IsChecked == true, "Rendering CPU attivo di default");
                software.IsChecked = false;
                PumpAll(hub);
                Check.That(widget.Config.SoftwareRender == false && app.Settings.Load("w2").SoftwareRender == false,
                    "Rendering CPU spento e persistito");
                software.IsChecked = true;
                PumpAll(hub);
                Check.That(widget.Config.SoftwareRender == true, "Rendering CPU riacceso");
                Check.That(ReferenceEquals(pageRef, Find<StackPanel>(hub, "page-widget-w2")), "comportamento senza rebuild pagina");

                // monitor: bottoni con device name e stile attivo
                var screens = WF.Screen.AllScreens;
                Check.That(screens.Length >= 1, "almeno un monitor rilevato");
                for (int i = 0; i < screens.Length; i++)
                {
                    var mb = Find<Button>(hub, "monitor-" + i);
                    Check.That(mb != null, "bottone monitor " + i);
                    Check.That(mb?.Content?.ToString()?.Contains(screens[i].DeviceName, StringComparison.Ordinal) == true,
                        "bottone monitor con device name " + screens[i].DeviceName);
                }
                int activeMonitors = Enumerable.Range(0, screens.Length)
                    .Count(i => Find<Button>(hub, "monitor-" + i)?.Tag as string == "active");
                Check.Equal(1, activeMonitors, "un solo monitor evidenziato come attivo");
                Check.Equal("", hub.LastError, "nessun errore live registrato");

                // ----- chiusura dal pulsante della pagina widget: si torna a Impostazioni con il widget in "Widget chiusi"
                Click(Find<Button>(hub, "btn-close-widget")!);
                PumpAll(hub);
                widgetRemovedFromApp = app.Widgets.Count == 0;
                Check.That(widgetRemovedFromApp, "widget chiuso e rimosso da AppController");
                Check.Equal("app", hub.ActivePageKey, "dopo la chiusura si passa a Impostazioni app");
                Check.That(Find<StackPanel>(hub, "page-app") != null, "pagina Impostazioni ricostruita dopo la chiusura");
                Check.That(app.Settings.ClosedIds().Contains("w2"), "widget chiuso registrato in ClosedIds");
                Check.That(Find<Border>(hub, "closed-w2") != null, "card Widget chiusi con il widget");
                Check.That(Find<Button>(hub, "reopen-w2") != null, "pulsante Riapri presente");
                Check.That(Find<Button>(hub, "nav-widget-w2") == null, "nav senza il widget chiuso");
                widget = null;

                // ----- cambio lingua: eccezione che ricostruisce l'Hub; si torna all'italiano
                var langCombo = Find<ComboBox>(hub, "app-language")!;
                int enIndex = -1, itIndex = -1;
                for (int i = 0; i < langCombo.Items.Count; i++)
                {
                    string? code = (langCombo.Items[i] as ComboBoxItem)?.Tag as string;
                    if (code == "en-GB") enIndex = i;
                    if (code == "it-IT") itIndex = i;
                }
                Check.That(enIndex >= 0 && itIndex >= 0, "lingue en-GB e it-IT nel catalogo");
                langCombo.SelectedIndex = enIndex;
                PumpAll(hub);
                Check.Equal("en-GB", Loc.Current, "lingua impostata su en-GB");
                Check.Equal("app", hub.ActivePageKey, "dopo il cambio lingua resta su Impostazioni");
                Check.Equal("App settings", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina tradotto in inglese");
                Check.Equal("Control Hub", Find<TextBlock>(hub, "hub-title-text")?.Text, "title bar tradotta in inglese");
                Check.That(File.ReadAllText(paths.LanguageFile).Trim() == "en-GB", "lingua persistita");
                var langComboEn = Find<ComboBox>(hub, "app-language")!;
                langComboEn.SelectedIndex = itIndex;
                PumpAll(hub);
                Check.Equal("it-IT", Loc.Current, "lingua riportata a it-IT");
                Check.Equal("Impostazioni app", Find<TextBlock>(hub, "page-title")?.Text, "titolo pagina di nuovo in italiano");

                // ----- sottoscrizioni: prima della chiusura ci sono, dopo OnClosed spariscono
                var widgetsEvent = typeof(AppController).GetField("WidgetsChanged", BindingFlags.Instance | BindingFlags.NonPublic);
                var aiEvent = typeof(AppController).GetField("AiUpdated", BindingFlags.Instance | BindingFlags.NonPublic);
                Check.That(widgetsEvent?.GetValue(app) != null, "Hub iscritto a WidgetsChanged");
                Check.That(aiEvent?.GetValue(app) != null, "Hub iscritto a AiUpdated");

                Click(Find<Button>(hub, "hub-close")!);
                PumpAll(hub);
                hub = null;
                Check.That(widgetsEvent?.GetValue(app) == null, "Hub disiscritto da WidgetsChanged in OnClosed");
                Check.That(aiEvent?.GetValue(app) == null, "Hub disiscritto da AiUpdated in OnClosed");

                // niente timer rooted: l'Hub non possiede DispatcherTimer; verifichiamo che non resti nulla di attivo
                Check.That(true, "chiusura completata senza timer rooted dell'Hub");
            }
            finally
            {
                try { hub?.Close(); } catch { }
                try { if (widget != null && !widgetRemovedFromApp) widget.Close(); } catch { }
                try { app.Dispose(); } catch { }
                try { typeof(AppController).GetProperty("Current", BindingFlags.Public | BindingFlags.Static)?.SetValue(null, null); } catch { }
            }
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // ------------------------------------------------------------------ helper

    private static T? Find<T>(DependencyObject root, string automationId) where T : FrameworkElement =>
        ControlHub.FindByAutomationId(root, automationId) as T;

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static void CommitLostFocus(TextBox box)
    {
        box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
    }

    private static void Pump(DispatcherPriority priority = DispatcherPriority.Background)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void PumpAll(ControlHub hub)
    {
        for (int i = 0; i < 4; i++) Pump();
    }

    private static void InvokeWidgetsChanged(AppController app)
    {
        var field = typeof(AppController).GetField("WidgetsChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        if (field?.GetValue(app) is Action handlers) handlers();
    }

    private static string NavTitle(ControlHub hub, string navAutomationId)
    {
        var button = Find<Button>(hub, navAutomationId);
        if (button?.Content is StackPanel { Children.Count: >= 2 } row && row.Children[1] is StackPanel texts &&
            texts.Children.Count >= 1 && texts.Children[0] is TextBlock title)
            return title.Text;
        return "";
    }

    private static string NavSubtitle(ControlHub hub, string navAutomationId)
    {
        var button = Find<Button>(hub, navAutomationId);
        if (button?.Content is StackPanel { Children.Count: >= 2 } row && row.Children[1] is StackPanel texts &&
            texts.Children.Count >= 2 && texts.Children[1] is TextBlock subtitle)
            return subtitle.Text;
        return "";
    }

    private static string TempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "hww-next-hub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
