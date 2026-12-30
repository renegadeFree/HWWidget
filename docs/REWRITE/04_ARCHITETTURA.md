# 04 · Architettura della riscrittura Rust

## 1. Vista d'insieme

Un solo processo (`HWWidgetRs.exe`, Tauri 2) ospita:
- il **backend Rust** (stato, sensori, AI, persistenza, sicurezza, finestre, tray, hotkey);
- due **superfici UI locali** servite da asset incorporati (`ui/`): l'Hub «Banco di misura» e le finestre widget;
- un **renderer condiviso** (`ui/shared/widget-renderer.js`) usato dalla finestra widget, dal palco dell'Hub, dal campione Aspetto e dalle miniature di Aggiungi.

```text
src-tauri/src/
  main.rs        CLI, single-instance, builder Tauri, tray, hotkey, thread sensori, eventi finestra
  commands.rs    IPC allowlist e orchestrazione (bootstrap, widget, preferenze, segreti, AI, HUD, sistema)
  state.rs       AppState (Arc<Mutex<…>>): widget, prefs, snapshot, AI, HUD, throttle salvataggi
  model.rs       WidgetConfig schema 2, enum, 8 preset, sanitizzazione, elementi e display name
  store.rs       JSON atomico (tmp + MoveFileExW), .bak impostazioni, preferenze, import legacy
  secrets.rs     secrets.dat = HWR1 + DPAPI CurrentUser + entropia; presence-only verso la UI
  sensors/mod.rs CPU/RAM/disco/rete (sysinfo + API native), GPU (NVML), SMBIOS, storico ring
  ai/            http.rs, deepseek.rs, costs.rs, cli_tokens.rs, mod.rs
  ai_task.rs     refresh single-flight + scheduler AI
  windows.rs     creazione/aggiornamento Hub e widget, sfondi DWM, posizione, click-through
  native_win.rs  interop Win32: angoli/bordo DWM, Acrylic legacy (SetWindowCompositionAttribute),
                 materiali Mica/Acrylic, stile TOOLWINDOW|NOACTIVATE, aree di lavoro dei monitor
  hud.rs         HUD per widget (clickThrough), toggle tutti / imposta tutti
  update.rs      aggiornamenti firmati: feed GitHub releases, verifica ECDSA P-256 (CNG/BCrypt)
                 + SHA-256, download, sostituzione exe e riavvio; scheduler (8 s, poi 6 h)
  hotkey.rs RegisterHotKey; autostart.rs HKCU Run; clipboard.rs
  selftest.rs    diagnostica offline --selftest
```

## 2. Avvio e ciclo di vita

1. `main` gestisce `--version`, `--help`, `--selftest`, `--import-legacy`, `--data-dir`, `--hub`; per i comandi CLI allega la console del processo padre (`AttachConsole`).
2. `AppPaths::resolve` → `AppState::new`: carica widget/preferenze, sincronizza `autostart` col registro. **Migrazioni una-tantum 2.3.0** (flag in `preferences.json`): se `lockedCleared=false` sblocca e salva i widget con `locked=true` (ereditati dalla classica); se `legacyKeysImported=false` chiama `secrets::migrate_legacy_keys` (`%APPDATA%\HWWidget\keys.dat`/`.bak`, DPAPI CurrentUser senza entropia) e importa solo una chiave DeepSeek classica `sk-` se il nuovo profilo non ne ha una valida (token/OpenAI/Anthropic solo se vuoti), poi marca il flag. Se il profilo è nuovo (né `preferences.json` né `widgets/` esistevano) e non ci sono widget, importa automaticamente i **soli widget** dalla HWWidget classica (`%APPDATA%\HWWidget\settings*.json`, colori/layout/posizioni inclusi, `locked=false`) tramite lo stesso `store::import_legacy` di `--import-legacy`; altrimenti crea il widget `main` predefinito. Poi inizializza `SensorEngine` e fa un primo campione.
3. Builder Tauri: plugin `single-instance` (la seconda istanza chiama `windows::show_hub`), `setup` crea l'Hub nascosto, apre i widget non chiusi, costruisce il tray, avvia il thread sensori, lo scheduler AI e il thread hotkey, mostra l'Hub se `--hub` o se nessun widget è visibile.
4. `on_window_event`:
   - Hub: `CloseRequested` → nasconde nel tray (non termina);
   - widget: `CloseRequested` → imposta `closed=true`, salva, nasconde; `Moved`/`Resized` → aggiorna posizione/dimensioni con salvataggio throttlato (350 ms) ed eventi.
5. Uscita solo dal tray o da `quit_app` (`app.exit(0)`).

## 3. Stato e flussi

- **Widget**: `bootstrap`/`get_widget` forniscono config, snapshot, storico, AI, lingua, `backdropApplied`. La finestra ascolta `metrics`, `ai-updated`, `ai-refreshing`, `widget-config`, `fit-request`, `backdrop-applied`, `hud-changed`, `preferences-changed`. Lo stato HUD di ogni widget è `config.clickThrough`, aggiornato dagli eventi `widget-config`.
- **Hub**: `bootstrap` + eventi; ogni modifica invia `update_widget` con la config completa (debounce ~120 ms lato UI); `widgets-changed` riallinea elenco e canali; il palco e le miniature usano lo stesso renderer con `preview:true`.
- **Sensori**: il thread legge l'intervallo minimo dei widget visibili (0,5–2 s), campiona `SensorEngine`, pubblica `SensorSnapshot` e aggiorna lo storico condiviso. `get_history(seconds)` restituisce fino a 600 s di serie per i grafici.
- **AI**: `ai_task::refresh` è single-flight; lo scheduler controlla ogni 10 s la scadenza (`aiRefreshMinutes`, default 15) e la presenza di segreti; gli errori finiscono in `status`, mai in panic. La verifica DeepSeek è separata (`verify_deepseek` non salva; il salvataggio avviene dopo esito positivo).
- **Persistenza**: un file per widget (`settings.json` per `main`, `settings-<id>.json` per gli altri), scrittura atomica con backup `.bak`; su lettura corrotta si tenta il backup e si riallinea il file. Preferenze in `preferences.json`.
- **Finestre**: widget trasparenti senza decorazioni (raggio 12, min 140×70, skip taskbar, topmost da config); `resizable(!cfg.locked)` e drag/resize attivi solo da sbloccati. `native_win` applica il chrome DWM come la classica (`DWMWA_WINDOW_CORNER_PREFERENCE=ROUND`, `DWMWA_BORDER_COLOR=NONE`, tema scuro/chiaro) così il vetro non lascia spigoli quadrati dietro gli angoli arrotondati. Materiali: `blur` = Acrylic legacy con tint legato a `PanelOpacity` (`SetWindowCompositionAttribute`, risolto a runtime), `mica`/`micaalt`/`acrylic` = `DWMWA_SYSTEMBACKDROP_TYPE` 2/4/3, `none` = piatto; notifica `backdrop-applied` e fallback CSS `no-backdrop`. Stile `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` come la classica; Tauri/tao riscrive l'exstyle a ogni cambio flag, quindi lo stile viene riapplicato sul thread del ciclo eventi dopo ogni modifica. `keepOnDesktop` = owner sul desktop shell (`Progman`/`WorkerW`, come `SetDesktopOwner` classico) così Win+D non nasconde il widget; `topmost`, `locked` (drag/resize), `clickThrough` da config. Posizione salvata come la classica: `monitor` + `offsetX/offsetY` relativi all'area di lavoro; posizione iniziale a cascata in alto a destra del monitor primario; «Reimposta posizione» (`reset_widget_position`) riporta lì il widget. Nota: al click la WebView2 dà comunque il focus alla finestra e Windows può disegnare il sottile bordo accento lungo il perimetro arrotondato; il vecchio rettangolo Acrylic dietro gli angoli è invece risolto dal chrome DWM.
- **Ridimensionamento**: con `locked=false` la finestra è `resizable` e Tauri (`tauri-runtime-wry`, `undecorated_resizing.rs`) crea una finestra figlia `TAURI_DRAG_RESIZE_BORDERS` spessa `SM_CXFRAME`/`SM_CYFRAME` (4 px a 100% DPI) che su `WM_NCHITTEST` restituisce `HTLEFT`/`HTRIGHT`/`HTTOP`/`HTBOTTOM`/`HT*` corner: il cursore di sistema diventa freccia (`sizewe`/`sizens`/`sizenwse`/`sizenesw`) e il resize è nativo. La WebView copre la zona 4–10 px: `widget.js` (`EDGE_Z=10`, `edgeMaskAt`/`edgeCursor`) imposta il cursore equivalente e `data-resize-edge` (il lato/angolo si accende di 3 px con `--wv-focus`, `::after`); il `pointerdown` sul bordo chiama `resize_widget` con `x`/`y` per i lati sinistro/superiore. La maniglia `.wv-resize` (18 px, basso a destra) resta un'alternativa. Durante il resize nativo Tauri emette `Resized` → `main.rs` aggiorna `width/height` e salva (throttle 350 ms); il renderer ha un `ResizeObserver` sul root → `handleResize` → `syncScale(true)`: riduce la scala `fit` se il contenuto non entra, oppure distribuisce lo spazio extra ai grafici (`--wv-extra`). La finestra non fa auto-grow durante il resize manuale (solo al cambio di struttura), quindi la dimensione scelta dall'utente resta.
- **HUD**: stato per widget in `config.clickThrough` (come `WidgetConfig.ClickThrough` classico). Hotkey `Ctrl+Alt+H`, fallback `Ctrl+Shift+H` → `hud::toggle` inverte tutti i widget aperti (`ToggleHudAll`); tray e `set_hud` impostano tutti allo stesso valore; il menu contestuale del widget toggla solo quel widget. Il backend applica `set_ignore_cursor_events` e riapplica lo stile; `state.hud_active` è solo il riepilogo «almeno un widget in HUD»; `hud-changed` resta emesso per l'Hub. Uscita da tray, menu contestuale o hotkey.
- **Tray**: menu (Apri Hub, Mostra/nascondi widget, HUD, Esci); clic sinistro mostra/nasconde, doppio clic apre l'Hub; icona generata in `icons/icon.png`.
- **Aggiornamenti**: `update.rs` legge `releases/latest` di GitHub (`api.github.com/repos/renegadeFree/HWWidget/releases/latest`, 1 richiesta/controllo, senza token), trova gli asset `update.json` e `HWWidgetRs.exe`, valida il manifest firmato (stringa canonica `hwwidget-update-v1\nversion\nsha256\nsize\nasset`, ECDSA P-256/SHA-256 verificata con CNG `bcrypt.dll`, chiave pubblica incorporata) e scende solo se `version > APP_VERSION`. Download con redirect manuali (max 5) e allowlist host GitHub; verifica dimensione+hash+firma; scrittura `HWWidgetRs.new.exe`, rinomina dell'exe in `HWWidgetRs.old.exe`, rinomina del nuovo e spawn con `HWWIDGET_UPDATE_WAIT_PID` (il nuovo attende l'uscita del vecchio prima di avviarsi, evitando il conflitto di single-instance); `cleanup_old_exe` all'avvio. `spawn_scheduler`: primo controllo dopo 8 s, poi ogni 6 h se `autoUpdate`; il controllo manuale («Controlla ora») è identico; `install_update` scarica e applica. Stato in `AppState.update`, eventi `update-status`, `bootstrap.update` e `updatesEnabled=true`.

## 4. UI

- **Hub** (`ui/hub.html/.css/.js`): «Banco di misura» — topbar telemetria 40 px, rotaia 80/64 px, routing hash (`#/plancia`, `#/widget/<id>`, `#/aggiungi`, `#/aspetto`, `#/ai/<provider>`, `#/impostazioni`), responsive 1120×760 e 900×620, tema chiaro/scuro/seguito dal sistema, accento configurabile, riduzione animazioni. Dettagli in `02_DESIGN_HUB.md`.
- **Widget** (`ui/widget.html/.css/.js` + `shared/widget-renderer.js`): 5 layout, 4 stili grafico, temi, colori metriche, sezioni AI/DeepSeek, popup dettagli, menu contestuale, drag, resize, fit altezza. Menu contestuale: Porta in primo piano, Adatta altezza, Blocca posizione e dimensioni, Layout, Grafica, Tema, Posizione (Sempre in primo piano, Tieni sul desktop (Win+D), Reimposta posizione), HUD, Apri Hub, Chiudi widget; si apre col tasto destro senza `focus()` programmatico e si usa col mouse. Con `locked=false` si trascina dal corpo e si ridimensiona dalla maniglia, dalla cornice nativa Tauri (0–4 px) o dai bordi/angoli JS (fino a 10 px, come `EdgeAt`/`StartResize`; i lati sinistro/superiore spostano la finestra via `resize_widget` con `x`/`y`); quando il puntatore è sui bordi il cursore è la freccia di ridimensionamento e il lato/angolo si accende. I colori personalizzati per elemento valgono solo per i layout Pannello / Pannello + grafici (come `WidgetView.cs` classico); Righe, Card e Tessere usano la palette del tema. Al ridimensionamento, se avanza spazio i grafici se lo dividono in parti uguali (`--wv-extra`, controparte di `_extraGraph`); se il contenuto non entra, la scala `fit` lo riduce.
- **Grafici**: Canvas 2D con DPR, stili Area/Linea/Barre/Scalini, gradiente, auto-scala con `niceMax`, serie doppie rete/disco; barre giornaliere DeepSeek. Nessuna libreria esterna.
- **Formattazioni**: `shared/format.js` replica soglie e unità C# (`Formats`): B/KB/MB/GB per secondo, link Gbps/Mbps, percentuali, temperatura, GHz, watt, token compatti, valuta `¥/$/€`.
- **Font**: Segoe UI Variable / Segoe UI / Cascadia Mono (locali); icone Segoe Fluent Icons con fallback testuale.

## 5. Modello dati e compatibilità

`WidgetConfig` mantiene i 40 campi dello schema 2 con nomi camelCase; enum lowercase (`rows|cards|tiles|panel|panelgraph`, `area|line|bars|step`, `system|dark|light`, `blur|mica|micaalt|acrylic|none`). `sanitized()` normalizza id, testi, clamp, colori, ordine, provider, budget e garantisce almeno un elemento visibile. Gli 8 preset sono in `model.rs` (unica fonte per Hub e UI). `--import-legacy` converte i campi abbreviati della vecchia HWWidget (`showNet`, `offX`, `hasPos`, `graphStyleName`, …) e salva solo i widget, sempre con `locked=false`; chiavi e backup non vengono letti da questo comando. Le chiavi classiche sono importate dalla migrazione una-tantum all'avvio e dal comando `import_legacy_secrets`.

## 6. Scelte e compromessi

- **Tauri vs egui**: Tauri permette di replicare fedelmente il widget e di costruire un Hub ricco con CSS/Canvas, mantenendo il backend in Rust; il costo è il runtime WebView2. Egui avrebbe evitato WebView2 ma richiesto di ridisegnare ogni controllo e raggiunto meno precisione visiva in tempi brevi. La sicurezza dell'originale (nessun contenuto remoto in WebView) è mantenuta: la WebView carica solo asset locali con CSP.
- **Sensori**: `sysinfo` per CPU/RAM/disco/rete + API native per SMBIOS, clock, `GetIfTable2`, NVML per GPU. Engine GPU per-engine e PDH per-core non sono stati portati: la lista engine è vuota e i core arrivano da sysinfo.
- **Disco**: il tasso somma l'IO dei volumi (sysinfo non espone il disco fisico); possibili doppi conteggi su partizioni dello stesso disco.
- **AI**: port fedele di saldo, usage DeepSeek, costi OpenAI/Anthropic e log CLI; chiamate sequenziali; nessun test di rete automatico.
- **Segreti**: nuovo formato `HWR1`/entropia applicativa; le chiavi della versione classica (DPAPI senza entropia) si importano una sola volta all'avvio se il nuovo profilo non ha una chiave `sk-` valida, oppure su richiesta dal Hub; il file classico non viene modificato e una chiave nuova valida non viene sovrascritta.
- **Aggiornamenti/installer**: aggiornamenti automatici firmati inclusi (canale GitHub Releases, chiave P-256; vedi §3); nessun installer MSI: `scripts/install.ps1` copia l'exe in `%LOCALAPPDATA%\Programs\HWWidgetRs`, crea il collegamento Start e imposta l'autostart. Il binario non è firmato Authenticode (nessun certificato CA); la fiducia è nella firma di release P-256.
