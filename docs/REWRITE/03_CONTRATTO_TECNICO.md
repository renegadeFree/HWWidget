# 03 · Contratto tecnico Rust ↔ UI

Documento operativo per l'implementazione: comandi Tauri, eventi, forme JSON e API del renderer condiviso. Tutti i payload sono camelCase. Le date sono RFC3339 UTC; i timestamp delle serie sono epoch ms.

## 1. Stack

- Backend: Rust 1.92, Tauri 2 (WebView2), `sysinfo 0.38.4`, `nvml-wrapper 0.13`, `ureq 3.6.1` (native-tls), `winreg 0.56`, DPAPI via FFI; DWM/Acrylic legacy/stile finestra via FFI in `native_win.rs` (non si usa più `window-vibrancy`, dipendenza transitiva di Tauri).
- Frontend: HTML/CSS/JS nativo, moduli ES, Canvas 2D. Nessun bundler, nessuna risorsa remota, nessun webfont. Font di sistema: Segoe UI Variable / Segoe UI / Cascadia Mono; icone Segoe Fluent Icons con fallback testuale.
- Dati: `%LOCALAPPDATA%\HWWidgetRs` (override `--data-dir`), isolati dalla vecchia app. Segreti: `secrets.dat` (magic `HWR1` + DPAPI CurrentUser + entropia).
- UI locale servita da `frontendDist: ../ui`; CSP rigida: nessuna connessione di rete dalla WebView.

## 2. Comandi Tauri (`invoke`)

| Comando | Ingresso | Ritorno | Note |
|---|---|---|---|
| `bootstrap` | — | `Bootstrap` | stato iniziale Hub/widget |
| `get_widget` | `{ id }` | `WidgetBootstrap` | stato iniziale finestra widget |
| `get_snapshot` | — | `SensorSnapshot` | ultimo campione |
| `get_history` | `{ seconds }` | `History` | serie ultimi N secondi |
| `get_ai` | — | `AiSnapshot` | ultimo snapshot AI |
| `create_widget` | `{ presetKey?: string }` | `WidgetConfig` | crea, salva, apre la finestra |
| `update_widget` | `{ config: WidgetConfig }` | `WidgetConfig` | salva e applica live |
| `close_widget` | `{ id }` | `null` | imposta `closed=true`, nasconde |
| `reopen_widget` | `{ id }` | `WidgetConfig` | riapre/mostra |
| `delete_widget` | `{ id }` | `null` | elimina config e finestra |
| `bring_widget_front` | `{ id }` | `null` | mostra e porta in primo piano |
| `fit_widget` | `{ id }` | `null` | invia `fit-request` alla finestra |
| `resize_widget` | `{ id, width, height, x?, y? }` | `WidgetConfig` | usato da Adatta/Altezza, maniglia e ridimensionamento dai bordi; `x` e/o `y` spostano la finestra (bordi sinistro/superiore; l'asse mancante resta quello corrente) |
| `reset_widget_position` | `{ id }` | `WidgetConfig` | «Reimposta posizione»: posizione a cascata sul monitor primario, monitor+offset salvati |
| `open_hub` | — | `null` | mostra e attiva l'Hub |
| `hide_hub` | — | `null` | chiude l'Hub nel tray |
| `minimize_hub` | — | `null` | minimizza l'Hub |
| `quit_app` | — | `null` | esce dall'app |
| `set_preferences` | `{ prefs: Preferences }` | `Preferences` | salva, applica lingua/tema/autostart |
| `save_secrets` | `{ input: SecretInput }` | `SecretsStatus` | campi vuoti = mantengono il valore |
| `import_legacy_secrets` | — | `SecretsStatus` | importa su richiesta le chiavi da `%APPDATA%\HWWidget\keys.dat` (versione classica); una chiave DeepSeek `sk-` già valida non viene sovrascritta; avvia la lettura AI |
| `verify_deepseek` | `{ apiKey, usageToken }` | `DeepSeekVerification` | solo verifica, non salva |
| `clear_secrets` | — | `SecretsStatus` | cancella tutte le chiavi |
| `refresh_ai` | — | `null` | avvia lettura in background; evento `ai-updated` |
| `toggle_hud` | — | `bool` | inverte `clickThrough` di tutti i widget aperti (`ToggleHudAll`); ritorna «almeno un widget in HUD» |
| `set_hud` | `{ enabled }` | `bool` | imposta `clickThrough = enabled` su tutti i widget aperti; ritorna «almeno un widget in HUD» |
| `hud_menu_closed` | `{ id }` | `null` | la WebView ha chiuso il menu aperto in HUD: ripristina il clic attraverso del widget (se `clickThrough` è ancora attivo) |
| `submenu_open` | `{ id, theme, lang?, items: [{ label, checked?, sep? }], anchor: { menuLeft, menuRight, groupTop }, seq, cornerRadius? }` | `null` | comando **async**: crea (una sola volta) la finestra popup `widget-submenu`, registra stato/ancoraggio e invia `submenu-set` al popup. `anchor` in pixel fisici dello schermo; `seq` è il numero di sequenza dell'operazione lato widget: il backend applica solo l'operazione più recente (aperture/chiusure possono incrociarsi). `cornerRadius` è il raggio effettivo del widget proprietario (px, default 8): il popup è una finestra a sé e riceve la stessa preferenza angoli DWM e lo stesso `--wv-radius` |
| `submenu_state` | — | `SubmenuState \| null` | stato corrente letto dal popup al caricamento (`{ owner, theme, lang, items, anchor, cornerRadius }`) |
| `submenu_fit` | `{ width, height }` | `null` | il popup comunica la dimensione misurata del pannello: il backend calcola la posizione (a destra del menu se c'è spazio nell'area di lavoro, altrimenti a sinistra, con clamp; in verticale allinea alla riga del gruppo con clamp), ridimensiona, posiziona e applica al popup la preferenza angoli DWM derivata da `cornerRadius` (ROUND / ROUNDSMALL / squadrato), poi mostra e attiva il popup (`show` + `set_focus` + `WM_SETFOCUS` inoltrato da wry alla WebView) e riapplica lo stile senza cornice. Se lo stato è assente (misura in ritardo dopo una chiusura) non fa nulla |
| `submenu_pick` | `{ index }` | `null` | il popup ha scelto la voce `index` (tra le voci senza separatori): il backend invia `submenu-pick` al widget proprietario, che esegue l'azione del proprio modello di menu |
| `submenu_hover` | `{ inside }` | `null` | il puntatore è entrato/uscito dal popup → `submenu-hover` al widget (evita la chiusura ritardata mentre lo si raggiunge) |
| `submenu_focus` | `{ focused }` | `null` | il documento del popup ha preso/perso il focus → `submenu-focus` al widget: il blur del widget causato dal popup non chiude il menu; un focus uscito verso desktop/altra finestra sì |
| `submenu_has_focus` | — | `bool` | controllo lato sistema (finestra popup visibile e in primo piano oppure focus di tastiera su un suo child): rete di sicurezza del widget nel timer di blur |
| `submenu_dismiss` | — | `null` | il popup chiede la chiusura (`Esc` nel popup) → `submenu-dismiss` al widget, che chiude menu e popup |
| `submenu_close` | `{ seq? }` | `null` | nasconde il popup e azzera lo stato; con `seq` applica solo se non è già arrivata un'operazione più recente |
| `check_update` | — | `UpdateStatus` | avvia il controllo aggiornamenti in background (thread); se `autoUpdate` è attivo prosegue con download, verifica firma e riavvio; eventi `update-status` |
| `install_update` | — | `UpdateStatus` | scarica, verifica (SHA-256 + ECDSA P-256) e installa l'aggiornamento disponibile, poi riavvia |
| `open_external` | `{ url }` | `null` | solo `https://platform.deepseek.com/` |
| `copy_text` | `{ text }` | `null` | appunti di sistema |
| `open_data_dir` | — | `null` | apre la cartella dati in Explorer |

## 3. Eventi (`window.__TAURI__.event.listen`)

| Evento | Payload | Destinatari |
|---|---|---|
| `metrics` | `SensorSnapshot` | tutti (Hub e widget) |
| `ai-updated` | `AiSnapshot` | tutti |
| `ai-refreshing` | `bool` | tutti |
| `widgets-changed` | `WidgetConfig[]` | tutti |
| `widget-config` | `WidgetConfig` | tutti (filtrare per `id`) |
| `preferences-changed` | `Preferences` | tutti |
| `corner-profile-changed` | `CornerProfile` (`{ radius, smallRadius, source }`) | tutti (Hub e widget): il watcher ha rilevato un cambio di stondatura (Windhawk modificato/avviato/chiuso). I widget aggiornano `--wv-radius`; l'Hub aggiorna i testi e le anteprime |
| `secrets-changed` | `SecretsStatus` | tutti |
| `fit-request` | `null` | solo alla finestra `widget-<id>` (`emit_to(EventTarget::webview_window("widget-<id>"))`; listener JS sul target `WebviewWindow`) |
| `backdrop-applied` | `{ id, applied }` | solo alla finestra `widget-<id>` (`emit_to`; listener JS sul target `WebviewWindow`) |
| `hud-changed` | `boolean` | tutti; riepilogo «almeno un widget in HUD» (i widget usano `config.clickThrough` da `widget-config`) |
| `hud-menu-open` | `{ x, y }` | solo al widget cliccato (`emit_to(EventTarget::webview_window("widget-<id>"))`; listener JS sul target `WebviewWindow`): l'hook globale (`WH_MOUSE_LL`) ha rilevato il tasto destro su un widget in clic attraverso visibile; il clic attraverso è già sospeso, la WebView apre il menu contestuale alle coordinate client logiche `x,y` |
| `hud-menu-close` | `null` | solo al widget che ha il menu (`emit_to`): chiudi il menu aperto in HUD (il backend ha già ripristinato il clic attraverso) |
| `submenu-set` | `SubmenuState` | solo alla finestra popup `widget-submenu` (`emit_to`): disegna le voci del gruppo e chiede `submenu_fit` |
| `submenu-pick` | `{ index }` | solo alla finestra `widget-<id>` proprietaria (`emit_to`): esegue l'azione della voce scelta e chiude menu/popup |
| `submenu-hover` | `{ inside }` | solo alla finestra `widget-<id>` proprietaria (`emit_to`): stato hover sul popup |
| `submenu-focus` | `{ focused }` | solo alla finestra `widget-<id>` proprietaria (`emit_to`): il popup ha preso/perso il focus |
| `submenu-dismiss` | `null` | solo alla finestra `widget-<id>` proprietaria (`emit_to`): chiusura richiesta dal popup (`Esc`) |
| `update-status` | `UpdateStatus` | tutti (l'Hub aggiorna la sezione Aggiornamenti) |

## 4. Forme dati

### Bootstrap
```json
{
  "version": "2.8.0",
  "paths": { "dataDir": "…", "widgetsDir": "…", "secretsFile": "…" },
  "widgets": [WidgetConfig],
  "prefs": Preferences,
  "secrets": SecretsStatus,
  "snapshot": SensorSnapshot,
  "history": History,
  "ai": AiSnapshot,
  "warnings": ["…"],
  "hudActive": false,
  "autostart": false,
  "updatesEnabled": true,
  "update": UpdateStatus,
  "legacyKeysAvailable": true,
  "cornerProfile": { "radius": 20, "smallRadius": 4, "source": "windhawk" }
}
```
`legacyKeysAvailable` è `true` se in `%APPDATA%\HWWidget` esiste un `keys.dat` (o `.bak`) leggibile con chiavi importabili; l'Hub mostra il riquadro «Importa dalla versione classica».
`UpdateStatus` = `{ state: "idle"|"checking"|"available"|"downloading"|"up_to_date"|"error", currentVersion, latestVersion, notes, publishedAt, error, progress, auto }`.
`CornerProfile` = `{ radius, smallRadius, source: "windhawk"|"windows" }`: raggi che Windows applica alle finestre `ROUND`/`ROUNDSMALL` su questo PC (20/4 con Windhawk `custom-corner-radius`; 8/4 con Windows senza mod). `source` indica se il rilevamento viene dal mod Windhawk o dal fallback Windows.
`SubmenuState` = `{ owner, theme, lang, items: [{ label, checked, sep }], anchor: { menuLeft, menuRight, groupTop }, cornerRadius }` (camelCase; `anchor` in pixel fisici; `items` senza separatori sono indicizzati 0..n-1 come li invia `submenu_pick`).
`WidgetBootstrap` = `{ config, snapshot, history, ai, language, hudActive, backdropApplied, widgetCornerRadius, cornerProfile }`. `hudActive` nel Bootstrap dell'Hub è il riepilogo; lo stato HUD effettivo di ogni widget è `config.clickThrough` (come `WidgetConfig.ClickThrough` classico). `widgetCornerRadius` è la preferenza globale degli angoli (`-1` = automatico), `cornerProfile` il profilo rilevato.

**HUD e menu contestuale**: con `config.clickThrough=true` il widget resta trasparente al mouse (clic sinistro e hover passano attraverso). Il tasto destro sopra un widget in clic attraverso **visibile** (non coperto) viene intercettato dall'hook globale di `hud_menu.rs`: il tasto destro è soppresso per la finestra sottostante, il clic attraverso del solo widget è sospeso (senza modificare `config.clickThrough`) e il widget cliccato riceve `hud-menu-open` con le coordinate client; alla chiusura del menu (azione scelta, clic fuori, `hud_menu_closed`, cambio HUD o chiusura) il clic attraverso viene ripristinato. Gli eventi di finestra sono **mirati** con `emit_to(EventTarget::webview_window("widget-<id>"))` (l'`emit` di Tauri 2 invierebbe a tutti i target) e i listener JS corrispondenti sono registrati con target `{ kind: "WebviewWindow", label: "widget-<id>" }`: il menu si apre solo sul widget cliccato. La zona del menu è quella del widget, più il popup del sottomenu: un clic fuori da entrambi chiude il menu e passa alla finestra sottostante; un clic dentro il popup del sottomenu (finestra separata `widget-submenu`) è gestito dal popup (`submenu_contains` nell'hook lo riconosce come «dentro» e non chiude il menu).

**Sottomenu (2.6.0)**: il menu principale resta HTML dentro la finestra del widget; i suoi sottomenu (Layout, Grafica, Tema, Posizione) sono mostrati in una **finestra popup separata** (`widget-submenu`, `ui/submenu.html` + `submenu.js`), una sola riusata per tutti i widget, trasparente, senza decorazioni/cornice, `skip_taskbar`, `always_on_top`, `focused(false)`, stile `NOACTIVATE` + bit di cornice rimossi (`set_widget_styles`). `widget.js` calcola l'ancoraggio dai bordi del menu e dalla riga del gruppo (`outerPosition` + `devicePixelRatio` + `getBoundingClientRect`), invia `submenu_open` con le voci del gruppo; il popup disegna e chiama `submenu_fit`; il backend posiziona con `place_submenu` (destra se c'è spazio nell'area di lavoro, altrimenti sinistra, altrimenti clamp; `y` clampato) e mostra. La scelta di una voce invia `submenu_pick` con l'indice; il widget esegue la stessa `_action` del proprio modello di menu. Ordine: ogni apertura/chiusura ha un `seq` crescente lato widget; il backend applica solo l'operazione più recente (una `submenu_close` non viene scavalcata da una `submenu_open` in ritardo e viceversa).

**DeepSeek uso — timeout, dati non aggiornati e retry (2.7.0)**: `DeepSeekUsage` ha due campi in più: `usageStale: bool` (i dati d'uso mostrati sono dell'ultima lettura riuscita, l'ultimo tentativo è fallito) e `usageFetchedUtc: string` (RFC3339 UTC dell'ultima lettura d'uso riuscita, anche quando `usageStale`). Le chiamate `usage/amount` e `usage/cost` usano un timeout dedicato di 90 s (`http::USAGE_TIMEOUT_SECS`); le altre chiamate AI restano a 20 s. `ai_task::merge_stale_usage(previous, fresh)`: se `fresh.deep.usageOk=false` ma esiste una lettura precedente riuscita (`usageOk=true` con modelli o giorni) e il tentativo riguardava il DeepSeek (saldo letto, problema DeepSeek o errore generale), conserva `models`, `days`, `todayCost`, `monthCost`, `todayValue`, `monthValue` precedenti e imposta `usageOk=true`, `usageStale=true`, `usageFetchedUtc` all'ora dell'ultima lettura buona; `balance`/`balanceValue`/`spent`/`available` e `status` restano quelli del tentativo nuovo. Senza lettura precedente o senza tentativo DeepSeek lo snapshot resta quello nuovo. `Widget`: se `usageStale` mostra i dati conservati con l'hint «<motivo> · dati non aggiornati · ultimo aggiornamento HH:mm» (es. «timeout della richiesta (90 s)» o «token di utilizzo non valido o scaduto: riprendilo da platform.deepseek.com.»); se manca l'uso e c'è un messaggio d'uso, l'hint mostra quel messaggio invece del generico «token di utilizzo non impostato o non valido». `Hub`: stato provider «Dati uso non aggiornati (HH:mm)» (livello warn) quando `usageStale`, con dettaglio dei messaggi. **Retry**: `AppState.ai_fail_streak` conta i tentativi consecutivi con problemi (`fresh.status` non vuoto); lo scheduler usa `retry_delay_secs(streak, aiRefreshMinutes*60)` = 20, 40, 80, 160, 320, 640 s, al massimo l'intervallo configurato (minimo 10 s); `streak=0` = intervallo normale. Gli errori di credenziali (`is_auth_failure_status`: token di utilizzo non valido/scaduto/troppo corto/mancante, token == API key, API key non valida, «deve iniziare con sk-») portano lo streak a 8 (nessun retry rapido: si attende l'intervallo o un nuovo salvataggio del token). `clear_secrets` azzera streak e `last_ai_fetch`.

**DeepSeek uso — finestra del grafico «Consumo» (2.8.1)**: `DeepSeekUsage.days` contiene gli **ultimi 7 giorni locali fino a oggi** (oggi incluso), in ordine crescente, con `date` (`YYYY-MM-DD`), `tokens`, `cost` e `label` (`DD/MM`); i giorni futuri restituiti dall'API (tutto il mese, a zero) sono esclusi e i giorni prima della finestra non entrano. Se la finestra inizia nel mese/anno precedente (giorni 1–6 del mese), `fetch_usage_core` richiede anche `usage/amount` e `usage/cost` del mese precedente (`month`/`year` della data d'inizio, timeout 20 s, **best-effort**: un errore HTTP o un JSON non valido del mese precedente non invalida l'uso e il grafico mostra i giorni disponibili) e ne usa i giorni solo per il grafico. `models`, `todayCost`/`todayValue`, `monthCost`/`monthValue` e saldo restano quelli del mese corrente. Esempio: il 1º gennaio 2027 `days` = 26/12–31/12/2026 + 1/1/2027. Il renderer (`drawDaily`, totale «Totale …», `aria-label` «… negli ultimi N giorni») e la sparkline dei canali dell'Hub usano `days`.

### WidgetConfig (schema 2, camelCase)
Campi: `schema`, `id`, `name`, `hasPosition`, `monitor`, `offsetX`, `offsetY`, `width`, `height`, `showNetwork`, `showCpu`, `showGpu`, `showRam`, `showDisk`, `showAi`, `showDeepSeek`, `showSecondary`, `showTitle`, `aiProviders`, `aiBudgets`, `order`, `layout` (`rows|cards|tiles|panel|panelgraph`), `graphStyle` (`area|line|bars|step`), `theme` (`system|dark|light`), `backdrop` (`blur|mica|micaalt|acrylic|none`), `panelOpacity`, `textScale`, `rowScale`, `uiScale`, `cornerRadius` (`null` = come globale, `0..40` = override in px), `colors`, `graphWidthScale`, `graphHeightScale`, `graphSeconds`, `intervalSeconds`, `topmost`, `keepOnDesktop`, `locked`, `clickThrough`, `closed`, `softwareRender`.

`showSecondary` (default `true`) è l'interruttore **«Metriche estese»** per widget (Hub → editor → Comportamento). In `rows`/`cards`/`tiles` aggiunge le letture secondarie di `readout` (CPU % · GHz · W; GPU % · °C · GB · GHz · W; RAM % · GB · velocità; disco lettura · scrittura · °C · RPM; rete ↓ · ↑ · link). In `panel`/`panelgraph` i valori extra sono nella riga del titolo della sezione, **allineati a destra (partono dal bordo destro della riga, dopo la ⓘ)** (CPU «GHz · W»; GPU «°C · GHz · W», con la memoria nella riga VRAM; RAM «GB», con la riga Uso in %; Disco «°C · RPM», con Lettura/Scrittura nella coppia di grafici; Rete «link», con Upload/Download nella coppia di grafici): nessuna riga o grafico aggiuntivo. Con `showSecondary=false` il pannello resta quello della 2.4.0 (GPU: Uso, Temp, VRAM; RAM: Uso in GB).

### Preferences
`{ language: "it"|"en", aiRefreshMinutes: 5|15|60|180, autoUpdate: true, autostart, hudHotkey, reduceMotion, theme: "system"|"dark"|"light", accent: "#RRGGBB", uiScale: 0.9|1|1.1|1.25, defaultBackdrop, defaultPanelOpacity, widgetCornerRadius: -1|0..40, legacyKeysImported: false, lockedCleared: false }`. `autoUpdate` (default `true`) abilita controllo all'avvio/ogni 6 h, download, verifica e installazione automatica; un vecchio `checkUpdatesStartup` viene ignorato. `legacyKeysImported` e `lockedCleared` sono i flag delle migrazioni una-tantum della 2.3.0 (import chiavi classiche; sblocco dei widget ereditati con `locked=true`). `widgetCornerRadius` (2.8.0, default `-1`) è il raggio angoli globale dei widget: `-1` = automatico (segue Windhawk/Windows), `0..40` = raggio manuale in px; assente o non valido → automatico.

### Angoli arrotondati (2.8.0)
Il raggio della finestra lo decide **DWM**: `DWMWA_WINDOW_CORNER_PREFERENCE` (33) = `1` (`DONOTROUND`, 0 px), `2` (`ROUND`, raggio di sistema), `3` (`ROUNDSMALL`, raggio piccolo). Con il mod Windhawk `custom-corner-radius` attivo i raggi di sistema sono `radius` (20) e `smallRadius` (4); senza mod (o mod disabilitato, o `HWWidgetRs.exe` tra gli `excludedPrograms`) Windows usa 8 e 4.

`corners.rs`: `detect()` restituisce `CornerProfile`. Windhawk è considerato attivo se c'è un processo `windhawk.exe`, `%ProgramData%\Windhawk\userprofile.json` ha `mods["custom-corner-radius"]` non disabilitato e il registro `HKLM\SOFTWARE\Windhawk\Engine\Mods\custom-corner-radius\Settings` è leggibile; legge `radius` e `smallRadius` (DWORD; `-1` = lascia il raggio originale: 8/4), `perCornerRadius` (quattro interi; il raggio della finestra è il massimo dei quattro, come fa il mod; i negativi ereditano `radius`) e `excludedPrograms[N]` (nome o percorso dell'eseguibile corrente). Senza Windhawk → default Windows 8/4. Il watcher (`corners::spawn_watcher`) ricontrolla ogni 2 s: se il profilo cambia aggiorna `AppState.corner_profile`, emette `corner-profile-changed` e riapplica la preferenza DWM a widget e popup.

**Raggio effettivo** (`corners::effective_radius`, stessa regola in `ui/shared/corners.js`): `config.cornerRadius` (override del widget) → `prefs.widgetCornerRadius` se ≥ 0 → `profile.radius` (automatico). Il valore è arrotondato e limitato a 0..40. **Preferenza DWM** (`corners::preference_for`): `≤ 0` → `DONOTROUND`; altrimenti si sceglie `ROUNDSMALL` se il raggio piccolo è più vicino del grande, altrimenti `ROUND`. Il CSS del pannello (`--wv-radius`) usa lo stesso raggio effettivo: il bordo combacia col vetro quando il valore è 0, `smallRadius` o `radius`; con valori manuali diversi il pannello si arrotonda a quel valore ma il vetro resta al raggio DWM più vicino (l'Hub mostra un avviso).

**Menu**: `widget.js` aggiunge il gruppo «Angoli arrotondati» con «Come globale (N px)» (`cornerRadius: null`), «Arrotondato (N px)», «Piccolo (N px)» (se diverso da arrotondato), «Squadrato (0 px)»; il sottomenu popup riceve `cornerRadius` e imposta `--wv-radius` sul proprio documento. **Hub**: Aspetto → «Angoli dei widget» (select Automatico (N px) / Personalizzato + slider 0..40, riga «Rilevato: …», avviso se il valore non combacia) e editor widget → Comportamento → «Angoli arrotondati» (interruttore «Come il globale (N px)» + slider «Raggio angoli»; spento = override). Il campione, l'anteprima del palco e le anteprime «Aggiungi» usano lo stesso raggio. L'evento `corner-profile-changed` aggiorna CSS, testi e anteprime senza ridisegnare l'editor.

### Migrazioni 2.3.0
- **Widget**: `convert_legacy` non eredita più `locked`; i widget importati nascono sbloccati. Al primo avvio della 2.3.0 (`lockedCleared=false`) i widget esistenti con `locked=true` vengono sbloccati e salvati; il menu «Blocca posizione e dimensioni» resta disponibile per ribloccare.
- **Chiavi**: al primo avvio della 2.3.0 (`legacyKeysImported=false`) si tenta la lettura di `%APPDATA%\HWWidget\keys.dat` (poi `.bak`, DPAPI CurrentUser senza entropia); una chiave DeepSeek classica valida (`sk-…`) sostituisce solo una chiave mancante o non `sk-`; il token di utilizzo e le chiavi OpenAI/Anthropic si copiano solo se il campo nuovo è vuoto. Il flag viene salvato anche se non c'è nulla da importare, così la cancellazione dei segreti dall'Hub non fa risuscitare le chiavi classiche.

### SensorSnapshot
```json
{
  "capturedUtc": "2026-…Z",
  "cpu": { "usagePercent": 18.2, "currentMhz": 4190, "maxMhz": 5400, "powerW": 49.5, "name": "…", "cores": [{ "name": "Core 0", "percent": 12.0 }] },
  "gpu": { "available": true, "name": "NVIDIA GeForce RTX 3080 Ti", "usagePercent": 20, "memoryUtilizationPercent": 24, "vramUsedGb": 2.9, "vramTotalGb": 12.0, "temperatureC": 52, "powerW": 93, "powerLimitW": 350, "clockMhz": 1800, "deviceCount": 1, "engines": [] },
  "ram": { "usedGb": 22.1, "totalGb": 64.0, "usagePercent": 34.5, "speedText": "6000 MT/s" },
  "disk": { "available": true, "readBytesPerSecond": 47000, "writeBytesPerSecond": 708000, "temperatureC": 47, "rpm": null, "volumes": [{ "name": "C:", "totalGb": 931, "freeGb": 320 }] },
  "network": { "downBytesPerSecond": 2700000, "upBytesPerSecond": 21000, "linkBitsPerSecond": 1000000000, "adapterName": "Ethernet", "adapterDescription": "…", "interfaces": [{ "alias": "Ethernet", "description": "…", "linkBitsPerSecond": 1000000000, "isPhysical": true }] }
}
```
Se un dato non è disponibile, il campo numerico è `0` e `available=false` (GPU/disco): la UI mostra `n/d`. `cpu.powerW` (watt del package RAPL, da `\Energy Meter(*)\Power`: `RAPL_Package0_PKG`, fallback somma `*_CORE`), `disk.temperatureC` (temperatura del disco fisico del volume di sistema via `StorageDeviceTemperatureProperty`, id 52) e `disk.rpm` sono opzionali e possono essere `null` (= `n/d`): RPM richiede SMART/ATA con privilegi amministrativi e non esiste per NVMe, quindi nell'app non elevata è sempre `null`.

### History
`{ cpu, cpuPower, gpuUsage, gpuTemp, gpuVram, gpuPower, gpuClock, ram, diskRead, diskWrite, diskTemp, netDown, netUp }`, ciascuno array di `{ t, v }` (t epoch ms, v valore numerico: percentuali, GB, watt, MHz, °C, byte/s; `0` quando la sorgente non è disponibile). `get_history` restituisce gli ultimi N secondi (max 600).

### AI
`AiSnapshot` = `{ fetchedUtc, status, deep, deepseekBalance, deepseekValue, deepseekSpent, openaiWeek, openaiMonth, openaiWeekValue, openaiMonthValue, anthropicWeek, anthropicMonth, anthropicWeekValue, anthropicMonthValue, codexTokens, claudeTokens, codexTokensValue, claudeTokensValue, codexWeekTokens }`.
`deep` = `{ balance, currency, spent, balanceValue, available, todayCost, monthCost, todayValue, monthValue, models: [{ key, name, tokens, requests, hit, miss, out, cost, hitPct, missPct, outPct }], days: [{ date, tokens, cost, label }], status, fetchedUtc, usageOk }`.
Stringhe formattate dal backend (stile italiano: `¥12,34`, `$6,50`, `1,2 M`); i valori numerici sono disponibili per i grafici/barre.
`DeepSeekVerification` = `{ ok, message, usage }`.
`SecretsStatus` = `{ deepseekApiKey, deepseekUsageToken, openaiAdminKey, anthropicAdminKey, readable, error }` (solo presenza, mai valori).
`SecretInput` = `{ deepseekApiKey, deepseekUsageToken, openaiAdminKey, anthropicAdminKey }` (stringhe vuote = mantieni).

## 5. Renderer widget condiviso (`ui/shared/widget-renderer.js`)

Unica fonte di rendering per finestra widget, palco dell'Hub, campione Aspetto e miniature di Aggiungi.

```js
import { createWidgetView } from './shared/widget-renderer.js';

const view = createWidgetView({
  preview: false,               // true = niente Tauri, niente refresh, niente popup interattivi
  onRefreshAi: () => invoke('refresh_ai'),
  onRequestFit: () => {},        // opzionale
});
view.mount(container, { config, snapshot, history, ai, language });
view.setConfig(config);          // aggiorna live (stesso id)
view.setSnapshot(snapshot);      // aggiorna valori + grafici (e appende alle serie)
view.setAi(ai);
view.setLanguage(language);
view.getRequiredHeight();        // px CSS necessari per il contenuto
view.destroy();
```

- `container` è un elemento qualsiasi; il renderer crea al suo interno `.wv-root[data-theme][data-layout]` e applica `--wv-*` (pannello, testo, colori).
- `mount` imposta il tema (system -> `prefers-color-scheme`), il layout, gli elementi visibili, i grafici e i testi. `setConfig` con cambio layout/elementi ricostruisce; altrimenti aggiorna in place. `setSnapshot` aggiorna testi/barre e ridisegna i canvas; non ricostruisce il DOM se il layout non cambia. `setAi` aggiorna le sezioni AI/DeepSeek.
- Stili in `ui/widget.css` con scope `.wv-root` (nessuna regola globale che tocchi l'Hub). Usa `ui/shared/format.js` e `ui/shared/charts.js` già presenti.
- Il renderer non usa `window.__TAURI__` e non registra eventi globali: li gestisce `widget.js`.
- La finestra widget (`ui/widget.html` + `widget.js` + `widget.css`) usa il renderer, gestisce `data-tauri-drag-region`, ridimensionamento (maniglia o bordi/angoli 0–10 px, interamente JS), `fit-request`, eventi Tauri, e un menu contestuale HTML con azioni principali (layout, stile grafico, tema, HUD, Hub, chiudi, adatta); i sottomenu del menu sono una finestra popup separata (`ui/submenu.html` + `ui/submenu.js`, stessi stili `.wv-menu` di `widget.css`). Il pannello ha sfondo `rgba(24,24,24,alpha)` con alpha calcolato in base a `backdrop`/`panelOpacity` (formula C#: blur → `(0.01+0.89*opacity)*0.45`; mica/micaalt/acrylic → `opacity`; none → `max(opacity, 0.85)`), bordo 1px e raggio 12; `data-theme=light` usa i colori chiari.
- Il renderer espone attributi ARIA utili (canvas `role="img"` + `aria-label`, bottoni con `aria-label`); in preview i controlli non sono focusabili e il contenitore è `aria-hidden="true"` a cura dell'Hub.

## 6. Note di sicurezza

- La WebView carica solo asset locali (`ui/`), CSP senza connessioni esterne; tutte le chiamate di rete stanno nel backend Rust.
- Le chiavi non vengono mai inviate al frontend: solo flag di presenza. Verifica DeepSeek e salvataggio sono separati; un campo vuoto non cancella.
- URL esterni: solo `https://platform.deepseek.com/` tramite browser di sistema.
- Aggiornamenti automatici: disattivati in questa build (nessun feed/chiave).
