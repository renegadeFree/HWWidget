using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HWWidgetNext.Models;
using HWWidgetNext.Services;
using Brush = System.Windows.Media.Brush;

namespace HWWidgetNext.Ui;

public partial class ControlHub
{
    // Riferimenti vivi della pagina "Impostazioni app" (azzerati a ogni Rebuild).
    private TextBlock? _keysStatus;
    private TextBlock? _verifyStatus;
    private TextBlock? _aiStatus;
    private TextBlock? _updateStatus;
    private TextBlock? _secretErrorText;
    private readonly List<KeyFieldRefs> _keyFields = new();
    private PasswordBox? _dsApiBox;
    private PasswordBox? _dsTokenBox;
    private PasswordBox? _openAiBox;
    private PasswordBox? _anthropicBox;
    private Button? _verifyButton;
    private bool _verifying;
    private bool _checkingUpdates;
    private HubFeedback _keysFeedback = HubFeedback.Empty;
    private HubFeedback _verifyFeedback = HubFeedback.Empty;
    private HubFeedback _updateFeedback = HubFeedback.Empty;
    private DateTime? _lastAiUpdatedUtc;

    private void ResetAppRefs()
    {
        _keysStatus = null;
        _verifyStatus = null;
        _aiStatus = null;
        _updateStatus = null;
        _secretErrorText = null;
        _verifyButton = null;
        _dsApiBox = null;
        _dsTokenBox = null;
        _openAiBox = null;
        _anthropicBox = null;
        _keyFields.Clear();
    }

    // ------------------------------------------------------------------ pagina impostazioni

    private void BuildAppPage()
    {
        PageHeader("Impostazioni app", "Comportamento generale di HW Widget su questo PC.");

        SubTitle("Lingua");
        BuildLanguageCard();

        SubTitle("AI e chiavi API");
        BuildAiExplainerCards();
        _page.Children.Add(BuildKeysCard());

        SubTitle("Aggiornamenti");
        _page.Children.Add(BuildUpdatesCard());

        SubTitle("Avvio e accesso");
        BuildStartupCards();

        SubTitle("Manutenzione");
        BuildMaintenanceCards();
        BuildClosedWidgetsSection();

        SubTitle("Informazioni");
        BuildInfoCards();
    }

    // ------------------------------------------------------------------ lingua

    private void BuildLanguageCard()
    {
        var options = Loc.Languages.Select(l => (l.Code, l.Name)).ToList();
        var combo = Combo(options, () => Loc.Current, OnLanguageChanged, "Lingua dell'interfaccia", "app-language", 190,
            "Scegli la lingua dell'interfaccia. La modifica viene applicata subito a Hub e widget.");
        _page.Children.Add(Card("\uE774", "Lingua", "Lingua dell'interfaccia.", combo, automationId: "card-language"));
    }

    private void OnLanguageChanged(string code)
    {
        if (_closed) return;
        if (string.Equals(code, Loc.Current, StringComparison.Ordinal)) return;
        Loc.Set(code);
        // Eccezione fra i controlli live: la lingua richiede di ricostruire l'Hub.
        _mutating++;
        try
        {
            foreach (var w in _app.Widgets.ToList())
            {
                try { w.ApplyConfig(); } catch { }
            }
        }
        finally { _mutating--; }
        _focusAfterBuildId = "app-language";
        Rebuild(PageApp);
    }

    // ------------------------------------------------------------------ spiegazioni AI

    private void BuildAiExplainerCards()
    {
        const string sectionText =
            "DeepSeek → saldo API ufficiale (con API key) e, per token, spesa e cache hit, API interne di platform.deepseek.com con token di sessione inserito a mano. " +
            "OpenAI/Anthropic → spesa API del mese e della settimana, con chiavi con permessi di fatturazione/amministratore. " +
            "I token totali di ChatGPT e Claude vengono letti dai log locali delle rispettive CLI, senza chiavi. " +
            "I limiti di reset degli abbonamenti (ChatGPT/Claude) non sono esposti da nessuna API pubblica. " +
            "Niente WebView2 e nessuna raccolta automatica di cookie, token o sessioni del browser.";
        _page.Children.Add(CardFull("\uE945", "Questa sezione", sectionText, null, automationId: "card-ai-info"));

        const string tokenText =
            "L'API ufficiale DeepSeek espone solo il saldo: token usati, spesa e cache hit si leggono dalle API interne di platform.deepseek.com, " +
            "le stesse della dashboard web, e servono il token di sessione del sito (NON la API key). " +
            "Come prenderlo: apri platform.deepseek.com nel browser e accedi → F12 → scheda Console → incolla " +
            "JSON.parse(localStorage.userToken).value e premi Invio → copia la stringa restituita (è lunga, inizia con eyJ). " +
            "Incollala nel campo \u201CToken di utilizzo DeepSeek\u201D e premi \u201CVerifica e salva token DeepSeek\u201D (oppure \u201CSalva chiavi\u201D e poi Verifica). " +
            "Il token scade: se i dati tornano n/d, ripeti la procedura.";

        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = Loc.T("Espressione per la Console (F12):"),
            Style = (Style)Resources["HubCardDesc"],
            Margin = new Thickness(0, 0, 0, 4),
        });
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        var code = SelectableText("JSON.parse(localStorage.userToken).value",
            "deepseek-console-expression", "Espressione da incollare nella Console",
            mono: true,
            helpText: "Apri la Console degli strumenti per sviluppatori (F12) su platform.deepseek.com e incolla questa espressione.");
        // Larghezza misurata sul font monospazio: l'espressione deve restare leggibile per intero
        // (il pulsante "Apri platform.deepseek.com" va a capo se lo spazio non basta).
        double codeWidth = 344;
        try
        {
            var typeface = new Typeface(Fx.MonoFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var measured = new FormattedText("JSON.parse(localStorage.userToken).value",
                System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, 11.5, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            codeWidth = Math.Max(300, Math.Ceiling(measured.WidthIncludingTrailingWhitespace) + 34);
        }
        catch
        {
            // DPI non disponibile (finestra non ancora inizializzata): larghezza prudenziale.
        }
        code.Width = codeWidth;
        code.HorizontalAlignment = HorizontalAlignment.Left;
        code.Margin = new Thickness(0, 0, 8, 8);
        row.Children.Add(code);
        var open = TextButton("Apri platform.deepseek.com nel browser", OpenDeepSeekSite,
            automationId: "open-deepseek");
        open.Margin = new Thickness(0, 0, 8, 8);
        open.ToolTip = Loc.T("Apre platform.deepseek.com nel browser predefinito (URL fisso HTTPS).");
        row.Children.Add(open);
        content.Children.Add(row);

        var warnRow = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        warnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        warnRow.Children.Add(new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = Fx.IconFont,
            FontSize = 12,
            Foreground = Res("Warn"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 8, 0),
        });
        var warnText = new TextBlock
        {
            Text = Loc.T("È una credenziale di sessione del tuo account: non condividerla e non incollarla in altri siti. Non viene raccolta automaticamente: la inserisci solo qui, viene cifrata con DPAPI e puoi cancellarla in qualsiasi momento."),
            Style = (Style)Resources["HubCardDesc"],
            Foreground = Res("TextSecondary"),
        };
        Grid.SetColumn(warnText, 1);
        warnRow.Children.Add(warnText);
        content.Children.Add(warnRow);

        _page.Children.Add(CardFull("\uE9D2", "Token di utilizzo DeepSeek (per token, spesa e cache hit)", tokenText, content,
            automationId: "card-ai-token-info"));
    }

    // ------------------------------------------------------------------ chiavi e AI

    private Border BuildKeysCard()
    {
        var content = new StackPanel();

        var pathBlock = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        pathBlock.Children.Add(new TextBlock
        {
            Text = Loc.T("File dei segreti"),
            Style = (Style)Resources["HubCardDesc"],
            Margin = new Thickness(0, 0, 0, 4),
        });
        pathBlock.Children.Add(SelectableText(_app.Paths.SecretsFile, "secrets-path", "Percorso del file dei segreti",
            helpText: _app.Paths.SecretsFile, wrap: true));
        content.Children.Add(pathBlock);

        // Avviso DPAPI/same-user e "nessun backup": sempre visibile, non solo in caso di errore.
        var dpapiRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        dpapiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dpapiRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dpapiRow.Children.Add(new TextBlock
        {
            Text = "\uE7BA",
            FontFamily = Fx.IconFont,
            FontSize = 12,
            Foreground = Res("Warn"),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 8, 0),
        });
        var dpapiText = new TextBlock
        {
            Text = Loc.T("Protezione DPAPI legata all'account Windows corrente: vale contro altri utenti e file copiati altrove, non contro programmi o malware che girano nello stesso profilo. Nessun backup: se il file viene perso o il profilo cambia, le chiavi vanno reinserite."),
            Style = (Style)Resources["HubCardDesc"],
            Foreground = Res("TextSecondary"),
        };
        Grid.SetColumn(dpapiText, 1);
        dpapiRow.Children.Add(dpapiText);
        content.Children.Add(dpapiRow);

        _secretErrorText = new TextBlock
        {
            Foreground = Res("Warn"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
            Visibility = Visibility.Collapsed,
        };
        WithId(_secretErrorText, "secrets-error");
        AutomationProperties.SetLiveSetting(_secretErrorText, AutomationLiveSetting.Polite);
        content.Children.Add(_secretErrorText);

        _dsApiBox = KeyField(content, "DeepSeek API key", "key-deepseek-api", "DeepSeekApiKey",
            "Chiave API ufficiale DeepSeek: serve per leggere il saldo. Non è il token di sessione del sito.");
        _dsTokenBox = KeyField(content, "Token di utilizzo DeepSeek", "key-deepseek-token", "DeepSeekUsageToken",
            "Token di sessione del sito platform.deepseek.com (non la API key): serve per token, spesa e cache hit. Scade: se i dati tornano n/d, ripetilo.");
        _openAiBox = KeyField(content, "OpenAI admin key", "key-openai-admin", "OpenAiAdminKey",
            "Chiave con permessi di fatturazione/amministratore: serve per la spesa API OpenAI del mese e della settimana.");
        _anthropicBox = KeyField(content, "Anthropic admin key", "key-anthropic-admin", "AnthropicAdminKey",
            "Chiave con permessi di amministrazione: serve per la spesa API Anthropic del mese e della settimana.");

        content.Children.Add(BuildRefreshIntervalRow());

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        void AddButton(Button button)
        {
            button.Margin = new Thickness(0, 0, 8, 8);
            buttons.Children.Add(button);
        }
        AddButton(TextButton("Salva chiavi", OnSaveKeys, accent: true, automationId: "save-keys", isDefault: true));
        AddButton(TextButton("Rileggi ora", OnReloadAi, automationId: "reload-ai", automationName: "Rileggi ora i dati AI"));
        _verifyButton = TextButton("Verifica e salva token DeepSeek", () => _ = VerifyDeepSeekAsync(),
            automationId: "verify-deepseek");
        AddButton(_verifyButton);
        AddButton(TextButton("Cancella chiavi salvate", OnClearKeys, danger: true,
            automationId: "clear-keys", automationName: "Cancella chiavi salvate"));
        content.Children.Add(buttons);

        _keysStatus = FeedbackLabel("keys-status");
        ApplyFeedback(_keysStatus, _keysFeedback);
        content.Children.Add(_keysStatus);

        _verifyStatus = FeedbackLabel("verify-status");
        ApplyFeedback(_verifyStatus, _verifyFeedback);
        content.Children.Add(_verifyStatus);

        _aiStatus = FeedbackLabel("ai-status");
        content.Children.Add(_aiStatus);

        RefreshKeyIndicators();
        RefreshAiStatusLabel();

        return CardFull("\uE72C", "Chiavi",
            "Salvate cifrate (DPAPI) in %LOCALAPPDATA%\\HWWidgetNext. I campi non vengono mai precompilati: lascia vuoto per mantenere la chiave salvata, scrivi un nuovo valore solo per sostituirla.",
            content, automationId: "card-keys");
    }

    private PasswordBox KeyField(StackPanel parent, string label, string id, string field, string hint)
    {
        var group = new StackPanel { Margin = new Thickness(0, 0, 0, 11) };

        var head = new Grid { Margin = new Thickness(0, 0, 0, 5) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = Loc.T(label),
            FontSize = 12.5,
            Foreground = Res("TextPrimary"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        });
        var indicator = new TextBlock
        {
            Text = Loc.T("Non salvata"),
            FontSize = 11.5,
            Foreground = Res("TextTertiary"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        };
        WithId(indicator, id + "-state");
        Grid.SetColumn(indicator, 1);
        head.Children.Add(indicator);
        group.Children.Add(head);

        var boxWrap = new Grid();
        var box = new PasswordBox
        {
            Style = (Style)Resources["HubPassword"],
            MaxLength = 8192,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        WithId(box, id);
        AutomationProperties.SetName(box, Loc.T(label));
        AutomationProperties.SetHelpText(box, Loc.T(hint) + " " + Loc.T("Lascia vuoto per mantenere la chiave salvata."));
        var placeholder = new TextBlock
        {
            Text = Loc.T("Lascia vuoto per mantenere la chiave salvata"),
            FontSize = 12,
            Foreground = Res("TextTertiary"),
            Margin = new Thickness(11, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        boxWrap.Children.Add(box);
        boxWrap.Children.Add(placeholder);
        void SyncPlaceholder() => placeholder.Visibility = box.Password.Length == 0 && !box.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
        box.PasswordChanged += (_, _) => { box.Tag = null; SyncPlaceholder(); };
        box.GotKeyboardFocus += (_, _) => SyncPlaceholder();
        box.LostKeyboardFocus += (_, _) => SyncPlaceholder();
        SyncPlaceholder();
        group.Children.Add(boxWrap);

        group.Children.Add(new TextBlock
        {
            Text = Loc.T(hint),
            Style = (Style)Resources["HubCardDesc"],
            Margin = new Thickness(0, 5, 0, 0),
        });
        parent.Children.Add(group);
        _keyFields.Add(new KeyFieldRefs { Field = field, Box = box, Indicator = indicator });
        return box;
    }

    private Grid BuildRefreshIntervalRow()
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        texts.Children.Add(new TextBlock
        {
            Text = Loc.T("Intervallo di aggiornamento automatico"),
            FontSize = 12.5,
            Foreground = Res("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
        });
        texts.Children.Add(new TextBlock
        {
            Text = Loc.T("Con widget AI o DeepSeek aperti, i dati vengono riletti con questo intervallo."),
            Style = (Style)Resources["HubCardDesc"],
            Margin = new Thickness(0, 2, 0, 0),
        });
        Grid.SetColumn(texts, 0);
        grid.Children.Add(texts);
        var combo = Combo(HubOptions.RefreshIntervals, () => _app.Preferences.Load().RefreshMinutes,
            OnRefreshIntervalChanged, "Intervallo di aggiornamento automatico", "refresh-interval", 150);
        Grid.SetColumn(combo, 1);
        grid.Children.Add(combo);
        return grid;
    }

    private void OnRefreshIntervalChanged(int minutes)
    {
        if (_closed) return;
        try
        {
            var prefs = _app.Preferences.Load();
            prefs.RefreshMinutes = minutes;
            _app.Preferences.Save(prefs);
            SetKeysFeedback(Loc.T("Intervallo di aggiornamento salvato: ") + Loc.T(HubOptions.LabelOf(HubOptions.RefreshIntervals, minutes)) + ".", HubFeedbackKind.Ok);
        }
        catch (Exception ex)
        {
            SetKeysFeedback(Loc.T("Impossibile salvare l'intervallo: ") + ex.Message, HubFeedbackKind.Error);
        }
    }

    private static bool HasSecret(AiSecrets secrets, string field) => field switch
    {
        "DeepSeekApiKey" => secrets.DeepSeekApiKey.Length > 0,
        "DeepSeekUsageToken" => secrets.DeepSeekUsageToken.Length > 0,
        "OpenAiAdminKey" => secrets.OpenAiAdminKey.Length > 0,
        "AnthropicAdminKey" => secrets.AnthropicAdminKey.Length > 0,
        _ => false,
    };

    /// <summary>Aggiorna le etichette "Salvata/Non salvata" leggendo dal SecretStore (mai i valori).</summary>
    private void RefreshKeyIndicators()
    {
        bool ok = _app.Secrets.TryLoad(out var secrets, out string error);
        foreach (var field in _keyFields)
        {
            bool present = ok && HasSecret(secrets, field.Field);
            field.Indicator.Text = !ok ? Loc.T("Non leggibile") : present ? Loc.T("Salvata") : Loc.T("Non salvata");
            field.Indicator.Foreground = Res(!ok ? "Warn" : present ? "Ok" : "TextTertiary");
            AutomationProperties.SetItemStatus(field.Box,
                ok ? (present ? Loc.T("Chiave salvata") : Loc.T("Nessuna chiave salvata")) : Loc.T("Stato non leggibile"));
        }
        if (_secretErrorText != null)
        {
            if (ok)
            {
                _secretErrorText.Text = "";
                _secretErrorText.Visibility = Visibility.Collapsed;
            }
            else
            {
                _secretErrorText.Text = "⚠ " + Loc.T("Impossibile leggere il file dei segreti: ") + error;
                _secretErrorText.Visibility = Visibility.Visible;
            }
        }
    }

    private void ClearKeyBoxes()
    {
        if (_dsApiBox != null) { _dsApiBox.Password = ""; _dsApiBox.Tag = null; }
        if (_dsTokenBox != null) { _dsTokenBox.Password = ""; _dsTokenBox.Tag = null; }
        if (_openAiBox != null) { _openAiBox.Password = ""; _openAiBox.Tag = null; }
        if (_anthropicBox != null) { _anthropicBox.Password = ""; _anthropicBox.Tag = null; }
    }

    private void SetKeysFeedback(string text, HubFeedbackKind kind = HubFeedbackKind.Info)
    {
        _keysFeedback = new HubFeedback(text, kind);
        ApplyFeedback(_keysStatus, _keysFeedback);
    }

    private void SetVerifyFeedback(string text, HubFeedbackKind kind = HubFeedbackKind.Info)
    {
        _verifyFeedback = new HubFeedback(text, kind);
        ApplyFeedback(_verifyStatus, _verifyFeedback);
    }

    private void SetUpdateFeedback(string text, HubFeedbackKind kind = HubFeedbackKind.Info)
    {
        _updateFeedback = new HubFeedback(text, kind);
        ApplyFeedback(_updateStatus, _updateFeedback);
    }

    private void OnSaveKeys()
    {
        if (_closed) return;
        AiSecrets existing;
        if (!_app.Secrets.TryLoad(out existing, out _)) existing = new AiSecrets();
        var next = existing.Clone();

        string apiRaw = _dsApiBox?.Password ?? "";
        string tokenRaw = _dsTokenBox?.Password ?? "";
        string openAiRaw = _openAiBox?.Password ?? "";
        string anthropicRaw = _anthropicBox?.Password ?? "";
        bool any = apiRaw.Trim().Length > 0 || tokenRaw.Trim().Length > 0 ||
                   openAiRaw.Trim().Length > 0 || anthropicRaw.Trim().Length > 0;
        if (!any)
        {
            SetKeysFeedback(Loc.T("Nessun campo compilato: le chiavi salvate restano invariate."), HubFeedbackKind.Info);
            return;
        }

        try
        {
            if (apiRaw.Trim().Length > 0)
            {
                string value = AiSecrets.NormalizeSecret(apiRaw);
                if (value.Length == 0) { SetKeysFeedback(Loc.T("La DeepSeek API key contiene caratteri non validi."), HubFeedbackKind.Error); return; }
                next.DeepSeekApiKey = value;
            }
            if (tokenRaw.Trim().Length > 0)
            {
                string value = AiSecrets.NormalizeToken(tokenRaw);
                if (value.Length == 0) { SetKeysFeedback(Loc.T("Il token di utilizzo DeepSeek contiene caratteri non validi."), HubFeedbackKind.Error); return; }
                next.DeepSeekUsageToken = value;
            }
            if (openAiRaw.Trim().Length > 0)
            {
                string value = AiSecrets.NormalizeSecret(openAiRaw);
                if (value.Length == 0) { SetKeysFeedback(Loc.T("La OpenAI admin key contiene caratteri non validi."), HubFeedbackKind.Error); return; }
                next.OpenAiAdminKey = value;
            }
            if (anthropicRaw.Trim().Length > 0)
            {
                string value = AiSecrets.NormalizeSecret(anthropicRaw);
                if (value.Length == 0) { SetKeysFeedback(Loc.T("La Anthropic admin key contiene caratteri non validi."), HubFeedbackKind.Error); return; }
                next.AnthropicAdminKey = value;
            }
            next.Normalize();
            if (HubValidation.TokenEqualsApiKey(next.DeepSeekApiKey, next.DeepSeekUsageToken))
            {
                SetKeysFeedback(Loc.T("Il token di utilizzo DeepSeek non può essere uguale alla DeepSeek API key: sono due credenziali diverse."), HubFeedbackKind.Error);
                return;
            }
            _app.Secrets.Save(next);
        }
        catch (Exception ex)
        {
            SetKeysFeedback(Loc.T("Impossibile salvare le chiavi: ") + ex.Message, HubFeedbackKind.Error);
            return;
        }

        ClearKeyBoxes();
        SetVerifyFeedback("", HubFeedbackKind.Info);
        RefreshKeyIndicators();
        SetKeysFeedback(Loc.T("Chiavi salvate. Lettura AI avviata."), HubFeedbackKind.Ok);
        _lastAiUpdatedUtc = null;
        _app.RefreshAi();
        RefreshAiStatusLabel();
    }

    private void OnReloadAi()
    {
        if (_closed) return;
        _app.RefreshAi();
        SetKeysFeedback(Loc.T("Lettura AI avviata."), HubFeedbackKind.Info);
        RefreshAiStatusLabel();
    }

    private void OnClearKeys()
    {
        if (_closed) return;
        MessageBoxResult answer;
        try
        {
            answer = MessageBox.Show(this,
                Loc.T("Cancellare tutte le chiavi salvate su questo PC? Le chiavi verranno rimosse dal file dei segreti e i widget non potranno più leggere i dati AI finché non ne inserisci di nuove."),
                AppPaths.ProductName, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        }
        catch { return; }
        if (answer != MessageBoxResult.Yes) return;

        try { _app.Secrets.Clear(); }
        catch (Exception ex)
        {
            SetKeysFeedback(Loc.T("Impossibile cancellare le chiavi: ") + ex.Message, HubFeedbackKind.Error);
            return;
        }
        ClearKeyBoxes();
        SetVerifyFeedback("", HubFeedbackKind.Info);
        RefreshKeyIndicators();
        SetKeysFeedback(Loc.T("Chiavi salvate cancellate."), HubFeedbackKind.Ok);
        _lastAiUpdatedUtc = null;
        _app.RefreshAi();
        RefreshAiStatusLabel();
    }

    /// <summary>
    /// Verifica il token DeepSeek (usando i valori digitati o quelli salvati), salva solo se
    /// la verifica ha esito positivo e poi rilegge i dati AI. Nessun segreto nei messaggi.
    /// </summary>
    private async Task VerifyDeepSeekAsync()
    {
        if (_closed || _verifying) return;

        AiSecrets existing;
        if (!_app.Secrets.TryLoad(out existing, out _)) existing = new AiSecrets();
        string apiRaw = _dsApiBox?.Password ?? "";
        string tokenRaw = _dsTokenBox?.Password ?? "";
        string api, token;

        if (apiRaw.Trim().Length == 0) api = existing.DeepSeekApiKey;
        else
        {
            api = AiSecrets.NormalizeSecret(apiRaw);
            if (api.Length == 0) { SetVerifyFeedback(Loc.T("La DeepSeek API key contiene caratteri non validi."), HubFeedbackKind.Error); return; }
        }
        if (tokenRaw.Trim().Length == 0) token = existing.DeepSeekUsageToken;
        else
        {
            token = AiSecrets.NormalizeToken(tokenRaw);
            if (token.Length == 0) { SetVerifyFeedback(Loc.T("Il token di utilizzo DeepSeek contiene caratteri non validi."), HubFeedbackKind.Error); return; }
        }
        if (token.Length == 0)
        {
            SetVerifyFeedback(Loc.T("Inserisci il token di utilizzo DeepSeek (oppure salvalo prima) e riprova."), HubFeedbackKind.Warn);
            return;
        }
        if (HubValidation.TokenEqualsApiKey(api, token))
        {
            SetVerifyFeedback(Loc.T("Il token di utilizzo DeepSeek non può essere uguale alla DeepSeek API key: sono due credenziali diverse."), HubFeedbackKind.Error);
            return;
        }

        _verifying = true;
        if (_verifyButton != null) _verifyButton.IsEnabled = false;
        SetVerifyFeedback(Loc.T("Verifica del token DeepSeek in corso…"), HubFeedbackKind.Info);
        try
        {
            var result = await _app.Ai.VerifyDeepSeekAsync(api, token);
            if (_closed) return;
            if (!result.Ok)
            {
                string message = string.IsNullOrWhiteSpace(result.Message)
                    ? Loc.T("token di utilizzo non valido o scaduto.")
                    : result.Message.Trim();
                SetVerifyFeedback(Loc.T("Verifica non riuscita: ") + message, HubFeedbackKind.Error);
                return;
            }

            // Salvataggio solo dopo esito positivo.
            AiSecrets current;
            if (!_app.Secrets.TryLoad(out current, out _)) current = existing.Clone();
            var next = current.Clone();
            if (api.Length > 0) next.DeepSeekApiKey = api;
            next.DeepSeekUsageToken = token;
            next.Normalize();
            if (HubValidation.TokenEqualsApiKey(next.DeepSeekApiKey, next.DeepSeekUsageToken))
            {
                SetVerifyFeedback(Loc.T("Il token di utilizzo DeepSeek non può essere uguale alla DeepSeek API key: sono due credenziali diverse."), HubFeedbackKind.Error);
                return;
            }
            _app.Secrets.Save(next);

            ClearKeyBoxes();
            RefreshKeyIndicators();
            string okMessage = string.IsNullOrWhiteSpace(result.Message)
                ? Loc.T("Token di utilizzo DeepSeek verificato e salvato.")
                : result.Message.Trim();
            SetVerifyFeedback("✓ " + okMessage + " " + Loc.T("Lettura AI avviata."), HubFeedbackKind.Ok);
            SetKeysFeedback(Loc.T("Chiavi aggiornate dopo la verifica del token."), HubFeedbackKind.Ok);
            _lastAiUpdatedUtc = null;
            _app.RefreshAi();
            RefreshAiStatusLabel();
        }
        catch (Exception ex)
        {
            if (!_closed) SetVerifyFeedback(Loc.T("Verifica non riuscita: ") + ex.Message, HubFeedbackKind.Error);
        }
        finally
        {
            _verifying = false;
            if (!_closed && _verifyButton != null) _verifyButton.IsEnabled = true;
        }
    }

    private void OpenDeepSeekSite()
    {
        if (_closed) return;
        try
        {
            // URL costante HTTPS: nessun input dell'utente viene concatenato o aperto.
            Process.Start(new ProcessStartInfo(HubInfo.DeepSeekPlatformUrl) { UseShellExecute = true });
            SetKeysFeedback(Loc.T("Pagina di platform.deepseek.com aperta nel browser predefinito."), HubFeedbackKind.Info);
        }
        catch (Exception ex)
        {
            SetKeysFeedback(Loc.T("Impossibile aprire il browser: ") + ex.Message, HubFeedbackKind.Error);
        }
    }

    private void RefreshAiStatusLabel()
    {
        if (_aiStatus == null) return;
        HubFeedback feedback;
        if (_app.AiBusy)
            feedback = new HubFeedback(Loc.T("Lettura AI in corso…"), HubFeedbackKind.Info);
        else if (_lastAiUpdatedUtc is { } when)
            feedback = new HubFeedback(Loc.T("Ultima lettura AI completata alle") + " " + when.ToLocalTime().ToString("HH:mm:ss") + ".", HubFeedbackKind.Ok);
        else
            feedback = new HubFeedback(Loc.T("Lettura AI non ancora eseguita in questa sessione."), HubFeedbackKind.Info);
        ApplyFeedback(_aiStatus, feedback);
    }

    // ------------------------------------------------------------------ aggiornamenti

    private Border BuildUpdatesCard()
    {
        bool configured = _app.Update.IsConfigured;
        string version = HubInfo.VersionText(_app);
        var content = new StackPanel();

        var versionText = new TextBlock
        {
            Text = Loc.T("Versione installata") + ": " + version,
            Style = (Style)Resources["HubCardDesc"],
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8),
        };
        WithId(versionText, "update-version");
        content.Children.Add(versionText);

        if (!configured)
        {
            var notice = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            notice.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            notice.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            notice.Children.Add(new TextBlock
            {
                Text = "\uE7BA",
                FontFamily = Fx.IconFont,
                FontSize = 12,
                Foreground = Res("Warn"),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 8, 0),
            });
            var warn = new TextBlock
            {
                Text = Loc.T("Aggiornamenti automatici disattivati in questa build (canale non configurato)"),
                FontSize = 12.5,
                Foreground = Res("TextPrimary"),
                TextWrapping = TextWrapping.Wrap,
            };
            WithId(warn, "update-status");
            Grid.SetColumn(warn, 1);
            notice.Children.Add(warn);
            content.Children.Add(notice);
        }
        else
        {
            // Visibile e abilitato solo se il canale firmato è configurato in questa build.
            var toggle = Switch(() => _app.Preferences.Load().CheckUpdatesOnStartup, v =>
            {
                try
                {
                    var prefs = _app.Preferences.Load();
                    prefs.CheckUpdatesOnStartup = v;
                    _app.Preferences.Save(prefs);
                    SetUpdateFeedback(v ? Loc.T("Controlla aggiornamenti all'avvio: attivo.") : Loc.T("Controlla aggiornamenti all'avvio: disattivo."), HubFeedbackKind.Info);
                }
                catch (Exception ex)
                {
                    SetUpdateFeedback(Loc.T("Impossibile salvare la preferenza: ") + ex.Message, HubFeedbackKind.Error);
                }
            }, "Controlla all'avvio", "toggle-check-updates-startup",
                "All'avvio controlla se è disponibile una nuova versione firmata.", label: "Controlla all'avvio");
            toggle.Margin = new Thickness(0, 0, 0, 8);
            content.Children.Add(toggle);
        }

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        var check = TextButton("Controlla aggiornamenti", () => _ = CheckUpdatesAsync(),
            automationId: "check-updates", automationName: "Controlla aggiornamenti");
        check.Margin = new Thickness(0, 0, 8, 8);
        buttons.Children.Add(check);
        content.Children.Add(buttons);

        _updateStatus = FeedbackLabel("update-feedback");
        ApplyFeedback(_updateStatus, _updateFeedback);
        content.Children.Add(_updateStatus);

        string description = "Controllo e installazione solo da un canale firmato configurato in questa build: il manifest viene verificato prima di scaricare l'installer. " +
                             (configured
                                 ? "Le impostazioni di app e widget restano durante l'aggiornamento."
                                 : "Se il canale non è configurato, nessuna richiesta di rete viene effettuata all'avvio.");
        return CardFull("\uE895", "Aggiornamento automatico", description, content, automationId: "card-updates");
    }

    private async Task CheckUpdatesAsync()
    {
        if (_closed || _checkingUpdates) return;
        _checkingUpdates = true;
        SetUpdateFeedback(Loc.T("Controllo aggiornamenti in corso…"), HubFeedbackKind.Info);
        try
        {
            await _app.CheckForUpdatesManualAsync(this);
        }
        catch (Exception ex)
        {
            _checkingUpdates = false;
            if (!_closed) SetUpdateFeedback(Loc.T("Controllo aggiornamenti non riuscito: ") + ex.Message, HubFeedbackKind.Error);
            return;
        }
        _checkingUpdates = false;
        if (_closed) return;
        bool configured = _app.Update.IsConfigured;
        SetUpdateFeedback(
            configured
                ? Loc.T("Controllo aggiornamenti completato.")
                : Loc.T("Canale aggiornamenti non configurato: aggiornamenti automatici disattivati."),
            configured ? HubFeedbackKind.Ok : HubFeedbackKind.Warn);
    }

    // ------------------------------------------------------------------ avvio, manutenzione, chiusi, info

    private void BuildStartupCards()
    {
        _page.Children.Add(Card("\uE7E8", "Avvia con Windows", "Il widget parte da solo all'accesso.",
            Switch(() => _app.StartupEnabled, v => _app.SetStartup(v), "Avvia con Windows", "toggle-startup",
                "Avvia HW Widget Next automaticamente all'accesso con Windows."), automationId: "card-startup"));
        _page.Children.Add(Card("\uE8FD", "Hub dal tray", "Doppio clic sull'icona nella barra delle applicazioni.",
            ValueText("Attivo", automationId: "hub-tray-state"), automationId: "card-tray"));
        string hotkey = string.IsNullOrWhiteSpace(_app.HotkeyText) ? Loc.T("non disponibile") : _app.HotkeyText.Trim();
        _page.Children.Add(Card("\uE765", "Scorciatoia HUD", "Mostra/nascondi i clic attraverso sui widget.",
            ValueText(hotkey, mono: true, automationId: "hud-hotkey-text"), automationId: "card-hotkey"));
    }

    private void BuildMaintenanceCards()
    {
        _page.Children.Add(Card("\uE74D", "Chiudi tutti i widget", "Restano salvati: puoi riaprirli da qui.",
            TextButton("Chiudi tutti", CloseAllFromHub, automationId: "close-all-widgets", automationName: "Chiudi tutti i widget"),
            automationId: "card-close-all"));
        _page.Children.Add(Card("\uE7E8", "Uscita", "Termina HW Widget e rimuove l'icona dal tray.",
            TextButton("Esci", ExitFromHub, automationId: "exit-app", automationName: "Esci da HW Widget Next"),
            automationId: "card-exit"));
    }

    private void CloseAllFromHub()
    {
        if (_closed) return;
        RunWidgetOperation(() => _app.CloseAllWidgets());
        Rebuild(PageApp);
    }

    private void ExitFromHub()
    {
        if (_closed) return;
        try { _app.ExitAll(); }
        catch (Exception ex) { ReportError(Loc.T("Impossibile uscire dall'applicazione"), ex); }
    }

    private void BuildClosedWidgetsSection()
    {
        IReadOnlyList<string> closedIds;
        try { closedIds = _app.Settings.ClosedIds(); }
        catch { closedIds = Array.Empty<string>(); }
        if (closedIds.Count == 0) return;

        SubTitle("Widget chiusi");
        foreach (string closedId in closedIds)
        {
            string id = closedId;
            string name;
            try { name = Loc.T(_app.Settings.Load(id).DisplayName); }
            catch { name = id; }
            _page.Children.Add(Card("\uE9D9", $"Widget \u201C{name}\u201D",
                "Configurazione salvata: si riapre con posizione, dimensioni e layout originali.",
                TextButton("Riapri", () => ReopenFromHub(id),
                    automationId: "reopen-" + id,
                    automationName: Loc.T("Riapri") + " widget " + name),
                automationId: "closed-" + id));
        }
    }

    private void ReopenFromHub(string id)
    {
        if (_closed) return;
        RunWidgetOperation(() => _app.ReopenWidget(id));
        Rebuild(PageApp); // si resta su Impostazioni app
    }

    private void BuildInfoCards()
    {
        _page.Children.Add(CardFull("\uE946", "Cartella dati", "Impostazioni, widget, preferenze e segreti di HW Widget Next.",
            SelectableText(_app.Paths.DataDir, "data-dir-text", "Percorso della cartella dati", helpText: _app.Paths.DataDir, wrap: true),
            automationId: "card-data-dir"));

        _page.Children.Add(Card("\uE946", "Versione", "Versione installata di HW Widget Next.",
            ValueText(HubInfo.VersionText(_app), mono: true, automationId: "info-version"),
            automationId: "card-version"));

        _page.Children.Add(CardFull("\uE7E8", "Separazione dalla vecchia HWWidget",
            "HW Widget Next non legge e non modifica la vecchia installazione: dati, preferenze e segreti sono separati. La vecchia HWWidget usa %APPDATA%\\HWWidget, questa versione %LOCALAPPDATA%\\HWWidgetNext.",
            null, automationId: "card-isolation"));
    }
}
