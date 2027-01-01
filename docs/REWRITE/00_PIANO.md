# 00 · Piano di riscrittura Rust di HWWidget

> **Obiettivo**: riscrivere da zero HW Widget Next in Rust mantenendo l'estetica e il comportamento dei widget, ridisegnando completamente il Hub di controllo, con sicurezza e prestazioni almeno pari all'originale. Documenti collegati: [01_SPEC_FUNZIONALE.md](01_SPEC_FUNZIONALE.md), [02_DESIGN_HUB.md](02_DESIGN_HUB.md), [03_CONTRATTO_TECNICO.md](03_CONTRATTO_TECNICO.md).

## 1. Analisi dell'esistente

- **Base**: 21.084 righe C#/WPF/.NET 10, 8 preset, 5 layout, hub 980×720, 14 lingue storiche, sensori nativi (GetSystemTimes, PDH, SMBIOS, GetIfTable2, NVML), AI/DeepSeek, DPAPI, tray, hotkey, installer.
- **Punti di forza da conservare**: palette e tipografia del widget, sparkline con Area/Linea/Barre/Scalin i, compattezza dei 5 layout, preset unici, isolamento dati, segreti mai in chiaro, rete solo HTTPS verso host fissi, assenza di telemetria, aggiornamenti spenti senza canale firmato.
- **Debito da superare**: Hub WPF costruito a code-behind (oltre 2.000 righe tra `ControlHub`, `HubWidgetPage`, `HubAppPage`), layout a fisarmonica lungo e poco gerarchico; `HubTheme` XAML monolitico; duplicazione tra widget/hub; `Formats` e cultura locale implicita; dipendenza da WPF/DPI per monitor.
- **Difetti noti dell'originale** (da non replicare): preset "TUTTO" no-op nel menu contestuale; `GraphSeconds=120` non esposto; budget DeepSeek non usato nel blocco AI; nessuna verifica di autenticità dei binari.

## 2. Scelta dello stack

**Scelto: Rust + Tauri 2 + UI locale HTML/CSS/JS (moduli ES, Canvas 2D).**

| Criterio | Rust + Tauri 2 | Rust + egui | C#/WPF (restare) |
|---|---|---|---|
| Riscrittura reale | Sì: backend nativo Rust, UI nuova | Sì | No |
| Fedeltà widget + nuovo Hub | Alta: CSS/Canvas pixel-accurate, design system vero | Media: ogni controllo va disegnato a mano | Alta ma legata al vecchio code-behind |
| Integrazione Windows | Tray, hotkey, DWM/vibrancy, DPAPI, registro, FFI | Idem | Nativa |
| Sicurezza | WebView2 **solo locale**, CSP senza rete, IPC in allowlist, tutte le chiamate HTTPS nel backend | Superficie minima, nessuna WebView | WebView2 già rimossa |
| Peso/dipendenze | Binario Rust snello + WebView2 già presente su Win11 | Binario singolo, nessun runtime | ~70 MB self-contained |
| Velocità di sviluppo UI | Alta (skill di design frontend, iterazione rapida) | Bassa | Media |

- **"Blood"**: non è un ecosistema maturo per app desktop Windows con tray, DWM, WebView2 e accesso hardware; Rust offre tutto questo con maturità e toolchain già installata (1.92). Scelta: **Rust**.
- **Tauri e la scelta sicurezza dell'originale**: la WebView2 serve **solo** a renderizzare asset locali (`ui/`, CSP `default-src 'self'`, `connect-src` limitato a IPC), non carica siti, non gestisce cookie né sessioni DeepSeek, non cattura token. Le credenziali si incollano a mano e restano nel backend. Il vantaggio di design giustifica il runtime; il rischio residuo (superficie WebView2) è mitigato da CSP, nessuna navigazione remota, comandi IPC in allowlist e input validato.
- **Pinning Rust 1.92**: `cargo-platform` è fissato a `0.3.3` nel `Cargo.lock`; `sysinfo 0.38.4`, `nvml-wrapper 0.13`, `ureq 3.6.1`, `winreg 0.56` sono compatibili con la toolchain installata. I materiali finestra e il chrome DWM non usano più `window-vibrancy` (che resta dipendenza transitiva di Tauri), ma `native_win.rs` come la classica (`SetWindowCompositionAttribute` e `DwmSetWindowAttribute`).

## 3. Architettura

```text
┌──────────────────────────── HWWidgetRs.exe (Tauri 2, Rust) ────────────────────────────┐
│ main.rs        CLI, single-instance, tray, hotkey, finestre, eventi finestra            │
│ commands.rs    IPC allowlist: bootstrap, widget CRUD, preferenze, segreti, AI, HUD       │
│ state.rs       AppState condiviso (Arc<Mutex<…>>): widget, prefs, snapshot, AI, HUD      │
│ model.rs       WidgetConfig schema 2, enum, 8 preset, sanitizzazione, elementi/ordine    │
│ store.rs       JSON atomico (MoveFileExW), .bak, preferenze, import legacy solo widget   │
│ secrets.rs     secrets.dat = HWR1 + DPAPI CurrentUser + entropia; mai verso il frontend  │
│ sensors/       SensorEngine: sysinfo + NVML + API native; storico ring 1200 punti        │
│ ai/            DeepSeek (saldo + usage), OpenAI/Anthropic costi, log CLI; HTTP fail-closed│
│ ai_task.rs     refresh AI single-flight + scheduler; eventi ai-updated/ai-refreshing     │
│ windows.rs     Hub, widget trasparenti, DWM Acrylic/Mica, posizione, HUD clic-through    │
│ hud.rs         toggle HUD; hud_menu.rs hook WH_MOUSE_LL per il menu in clic-through      │
│ hotkey.rs      RegisterHotKey Ctrl+Alt+H (fallback Ctrl+Shift+H)                         │
│ autostart.rs   HKCU Run; clipboard.rs; selftest.rs (--selftest offline)                  │
└───────────────────────────────────────┬─────────────────────────────────────────────────┘
                                        │ invoke / eventi (JSON camelCase)
┌───────────────────────────────────────┴─────────────────────────────────────────────────┐
│ ui/  (asset locali, nessuna rete)                                                        │
│  shared/format.js, charts.js, widget-renderer.js  ← unica fonte di rendering widget      │
│  widget.html/.css/.js   finestra trasparente, drag, resize, menu contestuale, popup      │
│  hub.html/.css/.js      nuovo Hub «Banco di misura» (6 pagine, hash routing, a11y)       │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

**Flussi principali**

1. **Avvio**: CLI → `AppPaths` → `AppState::new` (carica widget/prefs, crea `main` se vuoto, sincronizza autostart) → Hub nascosto → finestre widget visibili → tray → thread sensori (0,5–2 s) → scheduler AI (se segreti) → hotkey → Hub visibile se `--hub` o nessun widget visibile.
2. **Sensori**: un solo thread campiona e pubblica `SensorSnapshot` (evento `metrics`) + storico; l'Hub e tutti i widget condividono lo stesso campione. Il renderer mantiene le serie per i grafici e usa `get_history` all'apertura.
3. **Widget**: `widget.js` invoca `get_widget`, monta `widget-renderer.js`, ascolta eventi; ogni modifica (menu, resize, fit) chiama comandi che salvano e diffondono `widget-config`/`widgets-changed`. `Moved`/`Resized` aggiornano posizione/dimensioni con salvataggio throttlato.
4. **Hub**: `bootstrap` + eventi; `update_widget` con debounce ~120 ms; palco e miniature usano lo stesso renderer in `preview:true`; routing hash con back/forward.
5. **AI**: segreti DPAPI → `fetch_all` in thread (single-flight) → `ai-updated`; verifica DeepSeek separata dal salvataggio; refresh manuale e periodico (5/15/60/180 min).
6. **Segreti**: il frontend vede solo `SecretsStatus` (presenze); i campi vuoti mantengono il valore; la cancellazione rimuove il file; nessun backup.

## 4. Decisioni di prodotto e design

- **Widget fedeli**: stessi 5 layout, palette metriche, tipografia Segoe UI Variable/Cascadia Mono, grafici, soglie verdi/ambra/rosso, blocchi AI/DeepSeek, popup dettagli; stessa formula di opacità del pannello; tema chiaro/scuro/sistema; 8 colori + hex custom (applicati solo nei layout Pannello / Pannello + grafici, come la classica); angoli arrotondati nativi DWM + Acrylic legacy con tint; riempimento dello spazio extra da parte dei grafici al ridimensionamento (`_extraGraph`); posizione per monitor + offset relativo all'area di lavoro.
- **Hub nuovo — «Banco di misura»**: topbar di telemetria 40 px, rotaia strumenti 80/64 px, **palco** con anteprima viva 1:1 su pozzetto a griglia e tacche, **canali** al posto delle card, letture KPI in un'unica striscia con hairline, inspector a fisarmonica, pagine Plancia / Widget / Aggiungi / Aspetto / AI & provider / Impostazioni. Shell opaca grafite, vetro solo su widget e superfici transitorie. Dettagli in `02_DESIGN_HUB.md`.
- **IA**: un solo punto di verità; i widget e l'Hub leggono lo stesso renderer; niente iframe annidati né duplicazioni.
- **Localizzazione**: Italiano + English per le voci nuove; i testi storici del widget restano in italiano (come l'originale per le voci nuove). Preferenza `language` in `preferences.json`.
- **Preferenze globali**: tema, accento, scala UI, materiale/opacità predefiniti dei nuovi widget, riduzione animazioni, lingua, intervallo AI, autostart, hotkey.
- **Sicurezza**: restano i vincoli dell'originale (HTTPS fisso, no redirect, max 4 MB, timeout 20 s, nessun header auth su host diversi, nessun log di segreti/corpi, nessuna telemetria, solo `platform.deepseek.com` aperto nel browser di sistema). I segreti del nuovo profilo usano `HWR1` + entropia applicativa; dalla 2.3.0 le chiavi della versione classica (`keys.dat`, DPAPI CurrentUser senza entropia) si importano una sola volta all'avvio se il nuovo profilo non ha una chiave `sk-` valida, oppure su richiesta esplicita dall'Hub; i widget si importano con `--import-legacy` o automaticamente al primo avvio su profilo nuovo.
- **Aggiornamenti**: automatici e firmati (GitHub Releases, verifica ECDSA P-256 + SHA-256, riavvio); canale attivo dalla 2.2.0, disattivabile da Hub → Impostazioni.

## 5. Piano di esecuzione (fasi)

| Fase | Contenuto | Esito |
|---|---|---|
| P0 | Analisi funzionale + design system + spike Tauri (build, WebView2, bridge, pin Rust) | `01_SPEC`, `02_DESIGN`, `03_CONTRATTO`, spike ok |
| P1 | Scaffold Rust, modello schema 2, store atomico, DPAPI, CLI, selftest | `model/store/secrets/paths/selftest` + test |
| P2 | Backend sensori (CPU/GPU/RAM/disco/rete + storico) e AI (DeepSeek/OpenAI/Anthropic/log CLI) | moduli `sensors/`, `ai/` + test parser |
| P3 | Shell Tauri: finestre, tray, hotkey, HUD, comandi, eventi, persistenza posizioni | app avviabile end-to-end |
| P4 | Renderer condiviso + finestra widget (5 layout, grafici, AI, popup, menu) | widget fedeli + resize/fit |
| P5 | Nuovo Hub «Banco di misura» (6 pagine, routing, accessibilità, responsive 1120/900) | hub completo |
| P6 | Integrazione, test Rust + selftest, verifica visuale con screenshot, correzioni | build release + evidenze |
| P7 | Build script, README, documentazione finale (architettura, sicurezza, verifica, limiti) | consegna |

## 6. Criteri di accettazione

1. `cargo test` verde per modello/store/secret/parser AI/sensori (senza rete né hardware obbligatorio).
2. `HWWidgetRs.exe --selftest` offline verde; `--version`, `--help`, `--import-legacy` funzionanti; uscita corretta.
3. Avvio: tray + widget `main` (o configurati) visibili; `--hub` apre l'Hub; seconda istanza mostra l'Hub; chiusura Hub nel tray; uscita dal tray.
4. Widget: 5 layout selezionabili live, 4 stili grafici, 3 temi, colori metriche, scala/opacità, AI/DeepSeek, popup dettagli; drag, ridimensionamento con riempimento dei grafici, fit altezza; angoli arrotondati senza bordo quadro; posizione salvata per monitor+offset; HUD clic-through per widget con hotkey; colori/layout della versione classica ereditati al primo avvio.
5. Hub: tutte le 6 pagine operative; creazione/duplicazione/chiusura/riapertura widget; modifica live con salvataggio; filtri e miniature in Aggiungi; Aspetto applicato; chiavi salvate/verificate/cancellate con messaggi chiari; autostart.
6. Sicurezza: nessuna chiamata di rete dal frontend; nessun segreto in risposte/log; endpoint fissi; file segreti cifrato e senza backup; URL esterni limitati; CSP attiva.
7. Visuale: confronto screenshot con i riferimenti per i 5 layout; Hub conforme a `02_DESIGN_HUB.md`; nessun overflow a 1120×760 e 900×620; focus visibile e contrasto.
8. Documentazione: README Rust con build/uso; ARCHITETTURA, SICUREZZA, VERIFICA e LIMITI aggiornati; `build.ps1` per build/test/dist.

## 7. Limiti dichiarati e rischi

- **WebView2**: prerequisito runtime (presente su Win11); non è più un'app a binario singolo senza runtime. Il canale di rete della WebView è disabilitato da CSP.
- **Segreti**: nuovo formato `HWR1`, nessuna migrazione delle chiavi dalla vecchia app; l'import legacy copia solo i widget.
- **Hardware**: GPU NVIDIA via NVML; su AMD/Intel la sezione GPU mostra `n/d` (come l'originale). Engine GPU per-engine e dettagli PDH per-core possono essere semplificati rispetto all'originale; il fallback è `n/d`/liste vuote. Velocità RAM dipende da SMBIOS; rete dipende dai contatori disponibili.
- **Metriche estese (2.5.0, allineamento a destra dalla 2.5.1; riferimento Argus 0.10.1)**: `showSecondary` («Metriche estese» per widget) mostra nella riga del titolo, **allineati a destra (dopo la ⓘ)**, in Pannello/Pannello+grafici, potenza CPU (PDH `\Energy Meter(*)\Power`), temperatura disco (`StorageDeviceTemperatureProperty`), frequenza/watt GPU, GB RAM, RPM e link; in Righe/Card/Tessere le stesse voci sono nelle righe. **Non disponibili senza privilegi/driver**: temperatura CPU (in Argus richiede i sensori kernel, driver firmato PawnIO) e RPM (SMART/ATA, in Argus servizio privilegiato/dettagli disco; nessun RPM per NVMe) → «n/d». La temperatura disco è quella del disco fisico del volume di sistema. Riferimento: [Ray-lea/Argus](https://github.com/Ray-lea/Argus) (AGPL-3.0): usati solo elenco metriche e approccio, nessun codice copiato.
- **Desktop/Win+D**: `keepOnDesktop` è applicato (owner = desktop shell `Progman`/`WorkerW`, come la classica): con «Tieni sul desktop (Win+D)» i widget restano visibili con Win+D. Posizione (monitor + offset area di lavoro) e dimensioni sono persistenti; HUD, tray, topmost, click-through e ripristino multi-monitor sono coperti.
- **Widget senza attivazione**: i widget usano `WS_EX_NOACTIVATE` come la classica e, dalla 2.6.0, `native_win::set_widget_styles` rimuove anche i bit di cornice (`WS_CAPTION`/`WS_THICKFRAME`/`WS_SYSMENU`/`WS_MINIMIZEBOX`/`WS_MAXIMIZEBOX`): il bordo accento (arancione su questo PC) che Windows disegnava attorno al widget cliccato non compare più. Il menu contestuale (con «Blocca posizione e dimensioni», «Posizione», «Tieni sul desktop», «Reimposta posizione») funziona col mouse; **i sottomenu (Layout, Grafica, Tema, Posizione) si aprono in una finestra popup separata** (`widget-submenu`, `ui/submenu.html` + `submenu.js`), trasparente, senza cornice, topmost, ancorata al bordo del menu (a destra se c'è spazio nell'area di lavoro, altrimenti a sinistra, con clamp): dentro i widget larghi 316–326 px il sottomenu si sovrapponeva al menu. Una sola finestra popup riusata; il widget resta proprietario delle azioni (il popup invia l'indice scelto; apertura/chiusura ordinate con numero di sequenza; il popup segnala focus/blur così il blur del widget causato dal popup non chiude il menu). `Esc`/tastiera non raggiungono la finestra del widget (tranne `Esc` nel popup quando ha il focus). Anche con «HUD (clic attraverso)» attivo il tasto destro apre il menu: un hook globale (`WH_MOUSE_LL`) lo rileva solo sopra widget visibili (z-order), sospende il clic attraverso per la durata del menu e lo ripristina alla chiusura; il menu si apre **solo sul widget cliccato** (eventi `emit_to` mirati + listener JS sul target `WebviewWindow`); un clic sul popup del sottomenu non è «fuori dal menu» (`submenu_contains`). Il resize dei widget sbloccati è interamente JS (bordi/angoli 0–10 px + maniglia): la finestra non è mai ridimensionabile a livello di sistema, quindi non esiste la cornice nativa Tauri `TAURI_DRAG_RESIZE_BORDERS`. L'Hub resta una finestra normale e accessibile da tastiera.
- **Aggiornamenti firmati**: inclusi e attivi dalla 2.2.0 (canale GitHub Releases, firma ECDSA P-256 verificata con CNG + SHA-256). La 2.2.0 va installata manualmente una volta (le versioni precedenti non hanno l'updater); nessun installer MSI (script `install.ps1` per-utente). Binario non firmato Authenticode: manca un certificato CA (quello nel magazzino utente è scaduto nel 2024); la fiducia è nella firma di release P-256. La chiave privata di firma va custodita fuori dal repository (`%USERPROFILE%\.hwwidget\release-key.pem`).
- **DeepSeek usage — robustezza (2.7.0)**: l'endpoint `platform.deepseek.com/api/v0/usage/cost` può impiegare 20–40 s (misurati 21,6–39,3 s; `amount` 1–4 s e saldo rapido). Con il timeout unico di 20 s il refresh ogni 5 min falliva a intermittenza e lo snapshot, ricreato da zero, perdeva l'uso mostrando solo il saldo. Ora `amount`/`cost` usano un timeout dedicato di 90 s (`http::USAGE_TIMEOUT_SECS`); un tentativo fallito **non azzera** l'ultima lettura d'uso riuscita: `ai_task::merge_stale_usage` la conserva (saldo e messaggio del tentativo restano nuovi) con `usageStale=true` e `usageFetchedUtc`, e widget/Hub mostrano «dati non aggiornati · ultimo aggiornamento HH:mm» + il motivo reale (timeout, HTTP, token scaduto). Dopo errori transitori il prossimo tentativo usa un backoff (20, 40, 80, 160, 320, 640 s, al massimo l'intervallo `aiRefreshMinutes`); gli errori di credenziali (token scaduto/non valido, API key non valida) non fanno retry rapido e restano segnalati finché il token non viene reincollato nell'Hub (che salva e forza subito un refresh). Resta il limite del token di sessione incollato a mano (nessuna acquisizione automatica di token/cookie, scelta di sicurezza invariata).
- **DeepSeek usage**: le API interne della piattaforma non sono ufficiali e possono cambiare; il parser è fail-closed e mostra `n/d` con stato leggibile. Le chiavi OpenAI/Anthropic richiedono permessi amministratore/fatturazione. Dalla 2.8.1 il grafico «Consumo» copre gli ultimi 7 giorni locali fino a oggi (i giorni futuri del mese restituiti dall'API sono esclusi); se la finestra attraversa mese/anno il backend legge anche il mese precedente (timeout 20 s, best-effort) per mostrare i giorni dell'anno precedente, senza cambiarne i totali del mese corrente.
- **Angoli arrotondati (2.8.0)**: il raggio della finestra lo decide DWM/Windhawk (`custom-corner-radius`: `radius` 20 px, `smallRadius` 4 px; Windows senza mod: 8/4; `DONOTROUND`: 0). L'app rileva questi valori (processo Windhawk + `userprofile.json` + registro HKLM, in sola lettura, ogni 2 s), allinea il pannello CSS (`--wv-radius`) al raggio effettivo del widget e sceglie la preferenza DWM corrispondente (`ROUND`/`ROUNDSMALL`/`DONOTROUND`). Globale in Hub → Aspetto (automatico o manuale 0..40) e override per widget (editor → Comportamento e menu contestuale «Angoli arrotondati»: come globale, arrotondato, piccolo, squadrato). **Limiti**: un valore per-widget diverso da 0, `smallRadius` o `radius` non può cambiare la silhouette del vetro DWM (solo il pannello; l'Hub avvisa); `perCornerRadius` non è replicato per angolo (si usa il massimo); `SetWindowRgn` non ritaglia la composizione WebView2; solo Windows. Il rilevamento del cambio live del raggio è stato verificato simulando l'attivazione/disattivazione del mod (profilo `ProgramData` temporaneo), non modificando il Windhawk reale (richiede privilegi amministrativi): il percorso di lettura del registro è lo stesso usato da Windhawk e i valori 20/4 correnti sono stati rilevati.
- **Localizzazione**: IT/EN per le nuove superfici; le altre 12 lingue storiche non sono tradotte in questa iterazione.
- **Test su hardware**: i test automatici non richiedono GPU/rete; le verifiche hardware reali sono registrate in `VERIFICA.md`.
