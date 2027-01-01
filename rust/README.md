# HW Widget Rs

Riscrittura da zero di **HW Widget Next** in **Rust + Tauri 2**: widget di monitoraggio per Windows 11 con materiale Acrylic/Mica, grafici in tempo reale, cinque layout fedeli all'originale e un **nuovo Hub di controllo** — «Banco di misura» — interamente ridisegnato.

- **Prodotto**: HW Widget Rs 2.8.1 · `HWWidgetRs.exe` · Rust 1.92 + Tauri 2 + WebView2 locale.
- **Dati**: `%LOCALAPPDATA%\HWWidgetRs`, isolati dalla vecchia HWWidget (override `--data-dir`).
- **Primo avvio**: se il profilo è nuovo e esiste `%APPDATA%\HWWidget`, vengono importati automaticamente i **widget** della HWWidget classica (stessi colori, layout, posizioni, scala; sbloccati); le chiavi classiche si importano una sola volta se il nuovo profilo non ha una chiave DeepSeek `sk-` valida (backup e preferenze esclusi).
- **Segreti**: `%LOCALAPPDATA%\HWWidgetRs\secrets.dat` (magic `HWR1` + DPAPI CurrentUser + entropia applicativa). Nessun backup.
- **UI**: asset locali in `ui/`, CSP senza rete; tutte le chiamate HTTPS stanno nel backend Rust.
- **Documentazione**: [piano](../docs/REWRITE/00_PIANO.md) · [spec funzionale](../docs/REWRITE/01_SPEC_FUNZIONALE.md) · [design Hub](../docs/REWRITE/02_DESIGN_HUB.md) · [contratto tecnico](../docs/REWRITE/03_CONTRATTO_TECNICO.md).

## Funzionalità

| Area | Cosa fa |
|---|---|
| Rete | upload/download dell'adattatore attivo, link, grafici; elenco interfacce |
| CPU | utilizzo, frequenza, nome, **potenza in watt** (PDH `\Energy Meter(*)\Power`, fallback somma core); dettaglio per core |
| GPU | utilizzo, VRAM, temperatura, watt, clock da NVML (senza driver NVIDIA: `n/d`) |
| RAM | utilizzo e velocità configurata (SMBIOS), senza WMI |
| Disco | lettura/scrittura e volumi; **temperatura** del disco di sistema via `IOCTL_STORAGE_QUERY_PROPERTY` (id 52); RPM `n/d` senza SMART admin (null per NVMe) |
| Grafici | Area, Linea, Barre, Scalini; 30 s → 10 min; 0,5/1/2 s; auto-scala; gradiente |
| Layout | Righe compatte, Card per elemento, Tessere, Pannello, Pannello + grafici |
| Hub | «Banco di misura»: Plancia, editor Widget con palco 1:1, Aggiungi con miniature vive, Aspetto, AI & provider, Impostazioni |
| Widget | drag, ridimensionamento dai bordi/angoli (fino a 10 px, cursore a freccia + lato/angolo acceso) o dalla maniglia, adatta altezza, posizione persistente (monitor + offset), **angoli arrotondati adattivi** (seguono Windhawk/Windows, 20 px su questo PC; override per widget: come globale, arrotondato, piccolo, squadrato o slider 0–40 px in Hub → Comportamento), menu contestuale con blocco posizione/dimensioni (anche in HUD/clic attraverso, **solo sul widget cliccato**), sempre in primo piano, tieni sul desktop (Win+D), reimposta posizione; tema, materiali, colori, opacità, scala; **«Metriche estese» per widget** (`showSecondary`): in Pannello/Pannello+grafici i valori extra (GHz, watt, °C, RPM, GB, link) stanno nella riga del titolo **allineati a destra** (dopo la ⓘ), negli altri layout nelle righe/tessere |
| AI | DeepSeek saldo + uso/costi (token manuale; grafico «Consumo» adattivo come gli altri grafici, con gli ultimi 7 giorni reali fino a oggi anche a cavallo di mese/anno), OpenAI/Anthropic costi mese/settimana, token dai log locali Codex/Claude, budget per provider; import delle chiavi dalla versione classica (automatico una volta + pulsante in Hub) |
| Shell | tray, doppio clic Hub, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, click-through/HUD per widget, aggiornamenti automatici firmati |
| Sicurezza | DPAPI, niente segreti in UI/log, HTTPS fisso, no redirect, risposte max 4 MB, timeout 20 s, aggiornamenti verificati (SHA-256 + ECDSA P-256), dal legacy si importano widget e (una volta / su richiesta) le chiavi API |

## Requisiti e build

Serve Windows 10/11 x64 con WebView2 Runtime (presente su Windows 11), Rust 1.92 (toolchain MSVC) e Visual Studio Build Tools. In questo ambiente Rust è in `%USERPROFILE%\.cargo\bin`.

```powershell
# Controllo rapido
.\build.ps1 -Target check

# Test unitari (offline, senza rete né hardware obbligatorio)
.\build.ps1 -Target test

# Build release → dist\HWWidgetRs.exe + SHA-256
.\build.ps1 -Target build

# Test + build + selftest
.\build.ps1 -Target all

# Selftest offline dell'eseguibile
.\build.ps1 -Target selftest
```

Comandi equivalenti:

```powershell
cargo test --manifest-path src-tauri\Cargo.toml
cargo build --release --manifest-path src-tauri\Cargo.toml
Copy-Item src-tauri\target\release\hwwidget.exe dist\HWWidgetRs.exe
```

> **Nota Rust 1.92**: `Cargo.lock` fissa `cargo-platform 0.3.3` (l'ultima richiede Rust 1.97). Non eseguire `cargo update` globale senza ricontrollare; se il lock viene rigenerato, usare `cargo update cargo-platform --precise 0.3.3`.

## Uso

```text
HWWidgetRs.exe [--hub] [--data-dir <cartella>]
HWWidgetRs.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
HWWidgetRs.exe --selftest
HWWidgetRs.exe --version
```

- Avvio normale: tray + widget configurati. Clic sinistro sul tray: mostra/nascondi; doppio clic: Hub; tasto destro: menu (Hub, mostra/nascondi, HUD, esci).
- `--hub` apre l'Hub (anche nell'istanza già attiva tramite single-instance).
- Al primo avvio con profilo nuovo i widget della HWWidget classica presenti in `%APPDATA%\HWWidget` vengono importati automaticamente (sbloccati). Un profilo già esistente non viene mai sovrascritto; per riimportare a mano usare `--import-legacy`. Sempre una sola volta, se il nuovo profilo non ha una chiave DeepSeek `sk-` valida, viene importata la chiave classica da `keys.dat` (DPAPI senza entropia): il saldo torna visibile. In **Hub → AI & provider** c'è «Importa dalla versione classica».
- `--import-legacy` importa **solo i widget** da `%APPDATA%\HWWidget` (posizione, layout, colori, scala, grafici; sbloccati); non copia chiavi, backup o profili. `--force` sovrascrive. Le chiavi classiche sono gestite dalla migrazione una-tantum e dal pulsante nell'Hub (`import_legacy_secrets`).
- `--data-dir` isola dati e istanza (utile per profili separati e test).
- `--selftest` esegue controlli offline in una cartella temporanea rimossa al termine.
- HUD/clic attraverso: lo stato vive in ogni widget (`clickThrough`), come nella versione classica. `Ctrl+Alt+H` (oppure `Ctrl+Shift+H`) inverte tutti i widget aperti; il tray imposta tutti; il menu contestuale del widget toggla solo quel widget. In HUD i widget non ricevono clic (il tray resta accessibile), ma il **tasto destro apre comunque il menu del widget** se è visibile in quel punto: l'hook globale sospende il clic attraverso per il tempo del menu e lo ripristina alla chiusura (clic fuori incluso). Un clic sinistro normale continua ad attraversare il widget. Il menu si apre **solo sul widget cliccato**: `hud-menu-open`/`hud-menu-close`, `fit-request` e `backdrop-applied` sono inviati con `emit_to(EventTarget::webview_window("widget-<id>"))` e i listener di finestra in `widget.js` sono registrati sul target `WebviewWindow` del proprio widget.

### Aggiornamenti automatici

- L'app controlla all'avvio (dopo ~8 s) e ogni 6 ore l'ultima release GitHub di `renegadeFree/HWWidget` se `autoUpdate` è attivo (default). Se esiste una versione più nuova scarica `HWWidgetRs.exe`, verifica **dimensione, SHA-256 e firma ECDSA P-256** (chiave pubblica incorporata in `update.rs`), sostituisce l'eseguibile e si riavvia. Un aggiornamento non valido o non firmato viene rifiutato.
- In **Hub → Impostazioni → Aggiornamenti**: switch «Aggiornamenti automatici», stato, note della release, «Controlla ora», «Installa aggiornamento».
- Firma e pubblicazione: la chiave privata P-256 sta in `%USERPROFILE%\.hwwidget\release-key.pem` (fuori dal repository, ACL utente; backup `release-key.backup.pem`); la pubblica è in `src-tauri/src/update.rs` con fingerprint `48b1f8e74872246a3748177bc5c4a0b14603884889617a2398cce5ce44a39c6d`. Flusso di rilascio: `build.ps1 -Target all` → `scripts\sign-release.ps1 -Exe dist\HWWidgetRs.exe -Version X.Y.Z -Notes "…"` → commit, tag, push → `scripts\publish-release.ps1 -Version X.Y.Z`. La release deve includere `update.json`; viene marcata come latest.
- Installazione per-utente: `scripts\install.ps1` (copia in `%LOCALAPPDATA%\Programs\HWWidgetRs`, collegamento Start, autostart, avvio; nessun admin).
- Test/diagnostica: `HWWIDGET_UPDATE_FEED` può puntare a un JSON «latest release» locale (`http://127.0.0.1:<porta>` / `localhost`) o GitHub; firma, hash e versione più nuova restano obbligatori.
- Limite: nessun certificato Authenticode CA disponibile; la build è autenticata dalla firma di release P-256 (non da SmartScreen).

### Configurazione AI e DeepSeek

In **Hub → AI & provider**:

- **DeepSeek API key** (ufficiale, solo `/user/balance`): per il saldo.
- **Token di utilizzo DeepSeek** (opzionale, API interne dashboard): per token, cache, spesa di oggi/mese e grafico. Prendilo da `https://platform.deepseek.com/` → F12 → Console → `JSON.parse(localStorage.userToken).value`, incollalo e premi **Verifica e salva**. È una credenziale di sessione: non condividerla e cancellala quando non serve. Non viene raccolta automaticamente (nessuna WebView sul sito, nessun cookie, nessun hook JS).
- **OpenAI admin key** / **Anthropic admin key** (opzionali): spese del mese corrente UTC e ultimi 7 giorni tramite API di fatturazione; servono permessi admin/billing.
- **Token Codex/Claude**: letti in locale dai log delle rispettive CLI, senza chiavi.
- I budget mensili (USD) sono per widget (`config.aiBudgets`), modificabili in AI & provider o nella pagina del widget; il refresh AI è 5/15/60/180 min o manuale.

## Struttura

```text
rust/
  build.ps1                   build / test / selftest / dist
  src-tauri/
    Cargo.toml, Cargo.lock    dipendenze pinned per Rust 1.92
    tauri.conf.json           finestre, CSP, bundle, frontendDist
    capabilities/default.json permessi minimi (core + drag)
    icons/                    icona app (generata da scripts/make_icon.py)
    src/
      main.rs                 CLI, tray, hotkey, finestre, eventi, thread sensori
      commands.rs             IPC allowlist (bootstrap, widget CRUD, prefs, segreti, AI, HUD)
      state.rs                AppState condiviso
      model.rs                WidgetConfig schema 2, preset, sanitizzazione
      store.rs                persistenza atomica, backup, preferenze, import legacy
      secrets.rs              DPAPI CurrentUser + entropia, nessun backup; import chiavi classica (DPAPI senza entropia)
      sensors/mod.rs          CPU, GPU (NVML), RAM (SMBIOS), disco, rete, storico
      ai/                     DeepSeek, OpenAI/Anthropic, log CLI, HTTP fail-closed
      windows.rs, native_win.rs (DWM/Acrylic legacy, stile finestra, monitor), hud.rs,
      hud_menu.rs (hook WH_MOUSE_LL: tasto destro -> menu in HUD), hotkey.rs, autostart.rs,
      clipboard.rs, ai_task.rs, update.rs (updater firmato), selftest.rs
  ui/
    hub.html/.css/.js         nuovo Hub «Banco di misura»
    widget.html/.css/.js      finestra widget + menu contestuale
    shared/format.js          formattazioni (unità e soglie C#)
    shared/charts.js          sparkline e barre giornaliere (Canvas 2D)
    shared/widget-renderer.js renderer unico per widget, palco e miniature
  scripts/make_icon.py        generazione icona
  scripts/sign-release.ps1    firma release (update.json + .sha256), chiave in %USERPROFILE%\.hwwidget
  scripts/publish-release.ps1 release GitHub con asset firmati e latest
  scripts/install.ps1         installazione per-utente (Programs, Start, autostart)
docs/REWRITE/                 piano, spec, design, contratto, architettura, verifica
```

## Sicurezza in pratica

- Chiavi e token stanno solo in `secrets.dat` (DPAPI CurrentUser + entropia); nessun `.bak`, nessuna copia in chiaro, mai restituiti al frontend (solo flag di presenza). Le password non vengono precompilate; un campo vuoto mantiene il valore salvato.
- La WebView2 renderizza **solo** asset locali (`ui/`), con CSP `default-src 'self'` e nessuna connessione esterna; tutte le richieste di rete sono nel backend Rust verso endpoint fissi HTTPS.
- Risposte limitate a 4 MB, timeout 20 s, niente redirect automatici, nessun header di autenticazione su host diversi, nessun dump di risposte o segreti nei log.
- `--import-legacy` copia solo i JSON dei widget; le chiavi classiche si leggono solo per la migrazione una-tantum o su richiesta esplicita (`keys.dat`, max 128 KB, DPAPI CurrentUser senza entropia, solo i quattro campi chiave/token), il file classico non viene modificato e gli altri file della vecchia app non vengono toccati.
- Aggiornamenti automatici **attivi e firmati**: controllo di `releases/latest` su GitHub (senza token), download solo da host GitHub in allowlist, verifica SHA-256 + firma ECDSA P-256 con chiave pubblica incorporata; un artefatto manomesso o non firmato non viene installato. Il manifest `update.json` (max 256 KB) e l'exe (max 64 MB) sono firmati/verificati; la versione deve essere strettamente più nuova. Un `HWWIDGET_UPDATE_FEED` esplicito consente un feed di prova locale (solo loopback in HTTP), sempre con verifica della firma.
- Limite dichiarato: DPAPI e ACL non isolano da malware che gira nello stesso account. Vedi [05_SICUREZZA.md](../docs/REWRITE/05_SICUREZZA.md).

## Limiti dell'iterazione

- WebView2 è un prerequisito runtime (non più binario singolo senza runtime); il guscio e i pannelli del Hub sono opachi, il vetro vive sui widget.
- I segreti usano un nuovo formato `HWR1`; le chiavi della versione classica si importano una sola volta all'avvio se il nuovo profilo non ha una chiave DeepSeek valida, oppure su richiesta dall'Hub. Una chiave nuova valida non viene sovrascritta e il token di utilizzo attuale viene mantenuto.
- GPU solo NVIDIA via NVML; engine per-engine non esposti (lista vuota); il tasso disco somma i volumi (possibile doppio conteggio su partizioni dello stesso disco).
- Aggiornamenti automatici inclusi e firmati (vedi sopra); nessun installer MSI: installazione per-utente con `scripts\install.ps1`. Localizzazione IT/EN per le nuove superfici (le altre 12 lingue storiche non sono tradotte in questa iterazione).
- `keepOnDesktop`/Win+D è applicato (owner sul desktop shell): i widget restano visibili con Win+D. Posizione e dimensioni sono persistite come nella versione classica (monitor + offset relativo all'area di lavoro), quindi il ripristino multi-monitor funziona.
- I widget usano `WS_EX_NOACTIVATE` e non hanno i bit di cornice (`WS_CAPTION`/`WS_THICKFRAME`/`WS_SYSMENU`/`WS_MINIMIZEBOX`/`WS_MAXIMIZEBOX`): il bordo accento che Windows disegnava attorno al widget cliccato non compare più. Il menu contestuale si usa col mouse (anche in HUD, via hook globale sul tasto destro), `Esc`/tastiera non raggiungono la finestra del widget (tranne `Esc` nel popup del sottomenu, quando ha il focus); l'Hub resta una finestra normale. I sottomenu del menu si aprono in una finestra popup separata (`widget-submenu`, `ui/submenu.html` + `submenu.js`), trasparente, senza cornice e sempre in primo piano, ancorata al bordo del menu (a destra se c'è spazio, altrimenti a sinistra, con clamp all'area di lavoro); una sola finestra riusata, chiusa con la scelta, clic fuori, `Esc` o chiusura del menu. Il resize dei widget sbloccati è interamente JS (bordi/angoli 0–10 px + maniglia; la finestra è sempre non ridimensionabile a livello di sistema, niente cornice nativa Tauri).
- **Menu in HUD**: `hud_menu.rs` installa un hook `WH_MOUSE_LL`; intercetta il tasto destro solo sopra un widget con `clickThrough` visibile (controllo z-order: se coperto da un'altra finestra, il clic resta all'altra finestra), sopprime quel tasto destro per la finestra sotto, sospende il clic attraverso del solo widget per il tempo del menu (la config non cambia) e lo ripristina alla scelta, a un clic fuori o al cambio HUD. Un clic sul popup del sottomenu non è «fuori dal menu» (`submenu_contains`): lo gestisce il popup. Nessun altro evento viene bloccato o registrato.
- **DeepSeek (robustezza, 2.7.0)**: il grafico giornaliero (`wv-ds-canvas`) partecipa a `--wv-extra` come i grafici dei sensori e l'ultima sezione/scheda non aggiunge margini finali: a 316×456 il contenuto riempie 434/434 px con il grafico a 110 px (prima ~33 px di margine vuoto in fondo); allargando, il `fit` riduce la scala se il contenuto non entra. L'endpoint `usage/cost` di `platform.deepseek.com` è lento a intermittenza (21–39 s misurati): `amount` e `cost` usano ora un timeout dedicato di 90 s (`http::USAGE_TIMEOUT_SECS`) invece dei 20 s comuni; se un refresh fallisce il backend conserva l'ultima lettura d'uso riuscita (`usageStale`, `usageFetchedUtc`) e il widget la mostra con «dati non aggiornati · ultimo aggiornamento HH:mm» invece di azzerare tutto; il saldo resta aggiornato. Dopo errori transitori il retry è rapido con backoff (20, 40, 80, 160, 320, 640 s, max l'intervallo); gli errori di credenziali non fanno retry rapido. Lo stato `ai_fail_streak` è in `AppState`; `clear_secrets` lo azzera. **Finestra «Consumo» (2.8.1)**: il portale restituisce tutti i giorni del mese (anche futuri, a zero); `days` contiene solo gli ultimi 7 giorni locali fino a oggi. Se la finestra attraversa mese/anno (giorni 1–6), vengono letti anche `amount`/`cost` del mese precedente (timeout 20 s, best-effort) e usati solo per il grafico; modelli/«Oggi»/«Mese»/saldo restano del mese corrente (es. 1º gennaio 2027 → 26/12–31/12/2026 + 1/1/2027).
- **Metriche estese (Argus 0.10.1 come riferimento)**: in Pannello/Pannello+grafici l'header mostra, allineati a destra (dopo la ⓘ), CPU «GHz · W», GPU «°C · GHz · W» (memoria = riga VRAM), RAM «GB» (Uso = %), Disco «°C · RPM» (Lettura/Scrittura = coppia grafici), Rete «link» (Upload/Download = coppia grafici). Limiti: temperatura CPU non disponibile senza sensori kernel (Argus usa PawnIO); RPM richiede SMART admin (in Argus: servizio privilegiato/dettagli disco) e non esiste per NVMe → `disk.rpm=null` e «RPM n/d» con tooltip; temperatura = disco fisico del volume di sistema. Nessun codice AGPL copiato.
- **Angoli arrotondati (2.8.0)**: `corners.rs` rileva il raggio di finestra di Windhawk `custom-corner-radius` (processo `windhawk.exe`, `userprofile.json` con mod non disabilitato, registro HKLM: `radius` 20, `smallRadius` 4, `perCornerRadius`, `excludedPrograms`; in sola lettura) oppure il default Windows (8/4) e un watcher lo ricontrolla ogni 2 s emettendo `corner-profile-changed`. Il pannello CSS (`.wv-root { border-radius: var(--wv-radius) }`) viene allineato al raggio effettivo (override `config.cornerRadius` → globale `prefs.widgetCornerRadius` → rilevato) e la finestra riceve la preferenza DWM corrispondente (`ROUND` / `ROUNDSMALL` / `DONOTROUND`); il popup del sottomenu segue lo stesso raggio. **Limiti**: il vetro DWM può avere solo 0, `smallRadius` o `radius`: valori personalizzati diversi da questi arrotondano solo il pannello (l'Hub avvisa); `perCornerRadius` non è replicato per angolo (si usa il massimo); `SetWindowRgn` non ritaglia la composizione WebView2; solo Windows.
- La 2.2.0 andava installata una volta (la 2.1.0 non conteneva l'updater); dalla 2.2.0 in poi gli aggiornamenti automatici portano alla 2.3.0.

Dettagli e verifiche: [00_PIANO.md](../docs/REWRITE/00_PIANO.md), [04_ARCHITETTURA.md](../docs/REWRITE/04_ARCHITETTURA.md), [06_VERIFICA.md](../docs/REWRITE/06_VERIFICA.md).
