# HW Widget Rs 2.8.0

Widget di monitoraggio per Windows 11 con materiale Acrylic/Mica, grafici in tempo reale,
cinque layout fedeli alla versione classica e un nuovo Hub di controllo — «Banco di misura».

Questa è la riscrittura completa di HW Widget in **Rust + Tauri 2**: sostituisce
l'implementazione .NET 10/WPF della 2.0.0, che resta nel repository (`src/`, `tests/`,
`tools/`) solo come storico. L'applicazione pubblicata è `HWWidgetRs.exe` (sorgenti in
[`rust/`](rust/README.md)).

- **Ramo**: `fork/hwwidget-next` (la versione classica resta su `main`, tag `v1.2.4`).
- **Prodotto**: HW Widget Rs 2.8.0 · `HWWidgetRs.exe` · Rust 1.92 + Tauri 2 + WebView2 locale.
- **Dati**: `%LOCALAPPDATA%\HWWidgetRs`, isolati dalla vecchia HWWidget (override `--data-dir`).
- **Primo avvio**: se il profilo è nuovo, importa automaticamente i **widget** da
  `%APPDATA%\HWWidget` (colori, layout, posizioni, scala; sbloccati) e, sempre una sola
  volta, le **chiavi** della versione classica se il nuovo profilo non ha una chiave
  DeepSeek valida (`keys.dat`, DPAPI; backup e preferenze esclusi).
- **Segreti**: `%LOCALAPPDATA%\HWWidgetRs\secrets.dat` (`HWR1` + DPAPI CurrentUser + entropia),
  nessun backup, mai restituiti alla UI.
- **Documentazione**: [rust/README.md](rust/README.md) · [piano](docs/REWRITE/00_PIANO.md) ·
  [architettura](docs/REWRITE/04_ARCHITETTURA.md) · [sicurezza](docs/REWRITE/05_SICUREZZA.md) ·
  [verifica](docs/REWRITE/06_VERIFICA.md) · [CHANGELOG](CHANGELOG.md).

## Download e avvio

1. Scarica `HWWidgetRs.exe` e `HWWidgetRs.exe.sha256` dalla release e verifica l'hash:

   ```powershell
   Get-FileHash .\HWWidgetRs.exe -Algorithm SHA256
   ```

2. Chiudi la vecchia HWWidget (per evitare widget doppi al primo avvio).
3. Avvia `HWWidgetRs.exe`. Serve Windows 10/11 x64 con WebView2 Runtime (presente su Windows 11).

Al primo avvio con profilo nuovo i widget della classica presenti in `%APPDATA%\HWWidget`
vengono importati automaticamente (sbloccati): stessa disposizione sul monitor, stessi
colori, layout, scala e grafici. Un profilo già esistente non viene mai sovrascritto; per
riimportare a mano usare `--import-legacy [--force]`. Dalla 2.3.0, una sola volta, se il
profilo non ha una chiave DeepSeek valida viene importata quella `sk-…` della versione
classica: il **Saldo** torna visibile senza reinserire nulla. In alternativa (o per
reimportare) **Hub → AI & provider → «Importa dalla versione classica»**.

## Cosa c'è nella 2.8.0

| Area | Cosa fa |
|---|---|
| Sensori | CPU (uso, frequenza, core, **potenza in watt** da PDH `\Energy Meter(*)\Power`), GPU NVIDIA via NVML (uso, VRAM, temp, watt, frequenza), RAM con velocità SMBIOS, disco (**temperatura del disco di sistema** via IOCTL, lettura/scrittura; RPM solo con SMART admin → `n/d`), rete; grafici Area/Linea/Barre/Scalini da 30 s a 10 min |
| Layout | Righe compatte, Card per elemento, Tessere, Pannello, Pannello + grafici |
| Fedeltà classica | angoli arrotondati DWM **adattivi**: il pannello segue il raggio di finestra di Windhawk/Windows (20 px con il mod `custom-corner-radius`; rilevato all'avvio e ogni 2 s) o il raggio scelto; Acrylic legacy con tint; nessun bordo quadro; colori personalizzati solo in Pannello/Pannello+grafici; i grafici si dividono lo spazio extra al ridimensionamento (`_extraGraph`); posizione salvata come monitor + offset |
| Hub | «Banco di misura»: Plancia, Widget (editor con palco 1:1), Aggiungi, Aspetto, AI & provider, Impostazioni; tema chiaro/scuro, accento, scala, lingua IT/EN; **Aspetto → Angoli dei widget**: automatico (segue Windhawk/Windows, es. 20 px) o personalizzato 0–40 px, con rilevamento mostrato e avviso se il valore non combacia col vetro |
| Widget | drag, ridimensionamento dai bordi/angoli (0–10 px, interamente JS: cursore a freccia e lato/angolo acceso) o dalla maniglia, adatta altezza, menu contestuale con «Blocca posizione e dimensioni», Posizione (sempre in primo piano, tieni sul desktop, reimposta), **Angoli arrotondati** (come globale / arrotondato / piccolo / squadrato; override per widget anche in Hub → editor → Comportamento con slider), tema, materiali, opacità, scala, colori, popup dettagli; **sottomenu del menu in una finestra popup separata accanto al menu** (a destra, o a sinistra se manca spazio), che segue il raggio del widget; **nessun bordo accento di Windows al clic**; **tasto destro attivo anche in HUD/clic attraverso** e **solo sul widget cliccato**; **«Metriche estese» per widget** (GHz e watt di CPU/GPU, temperatura e RPM del disco, GB della RAM, link della rete) allineate a destra nella riga del titolo (dopo la ⓘ) in Pannello/Pannello+grafici e nelle righe negli altri layout |
| AI | DeepSeek (saldo ufficiale + token/uso/costi/giorno; il grafico «Consumo» si adatta alla dimensione del widget come gli altri grafici), OpenAI/Anthropic costi mese/settimana, token dai log CLI Codex/Claude, budget per provider; import una-tantum delle chiavi della versione classica e pulsante nell'Hub; **lettura DeepSeek robusta**: timeout dedicato di 90 s per l'endpoint `cost` (lento a intermittenza), se un refresh fallisce il widget conserva l'ultima lettura riuscita con l'avviso «dati non aggiornati · ultimo aggiornamento HH:mm», ritenta presto con backoff (20 s, 40 s, …) e non svuota più i dati mostrando solo il saldo |
| Shell | tray, doppio clic Hub, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, click-through/HUD per widget, **aggiornamenti automatici firmati** |
| Sicurezza | WebView solo asset locali con CSP; HTTPS fisso nel backend; DPAPI; risposte max 4 MB; nessun dump di segreti; aggiornamenti verificati con SHA-256 + firma ECDSA P-256 |

## Aggiornamenti automatici e firma

- **Canale**: GitHub Releases di `renegadeFree/HWWidget`. L'app controlla all'avvio (dopo ~8 s) e ogni 6 ore, scarica `HWWidgetRs.exe` della nuova release, ne verifica **dimensione, SHA-256 e firma ECDSA P-256** e lo installa riavviandosi. Si può disattivare da **Hub → Impostazioni → Aggiornamenti** (preferenza `autoUpdate`, attiva di default) o controllare a mano con **Controlla ora**.
- **Firma di release**: chiave ECDSA P-256 del progetto; la privata sta in `%USERPROFILE%\.hwwidget\release-key.pem` (fuori dal repository, ACL utente; backup `release-key.backup.pem`), la pubblica è incorporata in `rust/src-tauri/src/update.rs` (fingerprint `48b1f8e74872246a3748177bc5c4a0b14603884889617a2398cce5ce44a39c6d`). Ogni release include `update.json` (manifest firmato) e `HWWidgetRs.exe.sha256`.
- **Prima installazione**: la 2.1.0 non contiene l'updater, quindi la 2.2.0 va installata una volta (vedi sotto). Dalla 2.2.0 in poi gli aggiornamenti sono automatici.
- **Firma Authenticode**: non disponibile un certificato CA (l'unico certificato code-signing presente sul PC è scaduto nel 2024): il binario non è firmato Authenticode, la build è autenticata dalla firma di release P-256 verificata dall'updater.
- **Pubblicare una nuova release**: `rust\build.ps1 -Target all` → `rust\scripts\sign-release.ps1 -Exe dist\HWWidgetRs.exe -Version X.Y.Z -Notes "…"` → commit/tag/push → `rust\scripts\publish-release.ps1 -Version X.Y.Z -NotesFile <note.md>`.

## Build

Serve Windows 10/11 x64 con WebView2 Runtime, Rust 1.92 (toolchain MSVC) e Visual Studio
Build Tools. In questo ambiente Rust è in `%USERPROFILE%\.cargo\bin`.

```powershell
cd rust
.\build.ps1 -Target all      # test + release + selftest → dist\HWWidgetRs.exe + SHA-256
```

Comandi utili: `-Target check|test|build|selftest`. Dettagli e note sul pinning di Rust 1.92
in [rust/README.md](rust/README.md).

### Installazione per-utente

```powershell
cd rust
.\scripts\install.ps1     # copia in %LOCALAPPDATA%\Programs\HWWidgetRs, collegamento Start, autostart, avvia
```

L'installer non richiede privilegi admin, non tocca i dati in `%LOCALAPPDATA%\HWWidgetRs` e aggiorna l'autostart (`HKCU\...\Run\HWWidgetRs`) al nuovo percorso. Opzioni: `-NoShortcut`, `-NoAutostart`, `-NoLaunch`, `-InstallDir`.

## Uso

```text
HWWidgetRs.exe [--hub] [--data-dir <cartella>]
HWWidgetRs.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
HWWidgetRs.exe --selftest
HWWidgetRs.exe --version
```

- Avvio normale: tray + widget configurati. Clic sinistro sul tray: mostra/nascondi; doppio clic: Hub; tasto destro: menu (Hub, mostra/nascondi, HUD, esci).
- `--hub` apre l'Hub (anche nell'istanza già attiva tramite single-instance).
- `--import-legacy` importa **solo i widget** da `%APPDATA%\HWWidget` (sbloccati); non copia chiavi, backup o profili. `--force` sovrascrive. Le chiavi sono gestite dalla migrazione una-tantum e dal pulsante nell'Hub.
- `--data-dir` isola dati e istanza (utile per profili separati e test).
- `--selftest` esegue 13 controlli offline in una cartella temporanea rimossa al termine.
- HUD/clic attraverso: lo stato vive in ogni widget (`clickThrough`), come nella classica. `Ctrl+Alt+H` (o `Ctrl+Shift+H`) inverte tutti i widget aperti; il tray imposta tutti; il menu contestuale del widget toggla solo quel widget. **Con HUD attivo il tasto destro apre comunque il menu del widget** (l'hook globale lo rileva solo se il widget è visibile in quel punto, sospende il clic attraverso per il tempo del menu e lo ripristina alla chiusura; un clic fuori dal widget chiude il menu).

## Note, differenze e limiti dichiarati

- **WebView2** è un prerequisito runtime (presente su Windows 11); gli asset UI sono locali, con CSP `default-src 'self'` e nessuna rete dal frontend.
- **Segreti**: nuovo formato `HWR1`; dalla 2.3.0 le chiavi della versione classica si importano una sola volta all'avvio se il nuovo profilo non ha una chiave DeepSeek `sk-` valida, oppure su richiesta da **Hub → AI & provider** («Importa dalla versione classica»). Una chiave nuova valida non viene mai sovrascritta; il token di utilizzo attuale resta; il file classico non viene modificato.
- **Widget e menu**: i widget usano `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` e non hanno più i bit di cornice (`WS_CAPTION`/`WS_THICKFRAME`/`WS_SYSMENU`/…): un clic non fa comparire il bordo accento di Windows. Il menu contestuale si apre col tasto destro (voci: Porta in primo piano, Adatta altezza, Blocca posizione e dimensioni, Layout, Grafica, Tema, Posizione, HUD, Apri Hub, Chiudi widget) e si usa col mouse; `Esc`/tastiera non raggiungono la finestra del widget (l'Hub resta una finestra normale). I sottomenu (Layout, Grafica, Tema, Posizione) si aprono in una **finestra popup separata** (`widget-submenu`, `ui/submenu.html` + `submenu.js`), trasparente, senza cornice e sempre in primo piano, ancorata al bordo del menu: a destra se c'è spazio nell'area di lavoro, altrimenti a sinistra, con clamp ai bordi; è una sola finestra riusata, si chiude con la scelta, un clic fuori, `Esc` (quando ha il focus) o quando il menu si chiude. Il widget resta proprietario delle azioni (il popup manda solo l'indice scelto). I widget nascono **sbloccati** (anche quelli importati dalla classica); da sbloccati il resize dai bordi/angoli è gestito interamente dal JS (0–10 px; il puntatore mostra la freccia di ridimensionamento e il lato/angolo si accende) e dalla maniglia in basso a destra; il corpo si trascina. Non c'è più la cornice nativa Tauri (la finestra è sempre non ridimensionabile a livello di sistema).
- **Bordo accento (risolto nella 2.6.0)**: il bordo che Windows disegnava attorno al widget cliccato (arancione su questo PC) era legato ai bit di cornice della finestra: `native_win::set_widget_styles` li rimuove al momento della creazione e a ogni riapplicazione dello stile; il clic resta gestito normalmente e il widget non mostra più il bordo. Anche il popup del sottomenu nasce senza cornice e non mostra il bordo.
- **Angoli arrotondati (2.8.0)**: il raggio della finestra lo decide Windows/DWM e, se installato, il mod Windhawk `custom-corner-radius` (qui `radius` 20 px, `smallRadius` 4 px; senza Windhawk Windows usa 8/4). L'app **legge** (non modifica) le impostazioni del mod: processo `windhawk.exe`, `%ProgramData%\Windhawk\userprofile.json` e registro `HKLM\SOFTWARE\Windhawk\Engine\Mods\custom-corner-radius\Settings`; ricontrolla ogni 2 s e aggiorna da sola widget, popup e anteprime quando la stondatura cambia (nessun riavvio). Il pannello CSS usa lo stesso raggio del vetro (`--wv-radius`): con il raggio giusto si vede un solo arco, senza il doppio bordo interno che c'era con il pannello fisso a 12 px. **Globale**: Hub → Aspetto → «Angoli dei widget» (Automatico, oppure Personalizzato 0–40 px; «Ripristina aspetto» torna ad Automatico). **Per widget**: menu contestuale → «Angoli arrotondati» (Come globale, Arrotondato N px, Piccolo N px, Squadrato 0 px) oppure Hub → editor → Comportamento → «Angoli arrotondati» (interruttore «Come il globale» + slider). **Limiti**: DWM sa fare solo 0, il raggio piccolo o il raggio grande; un valore personalizzato diverso da questi arrotonda il pannello ma non può cambiare la silhouette del vetro (che resta al raggio DWM più vicino) e l'Hub lo segnala con un avviso. `perCornerRadius` di Windhawk non è replicato angolo per angolo (si usa il massimo); `SetWindowRgn` non ritaglia la composizione WebView2; la funzione è solo Windows.
- **Menu in HUD**: un hook globale del mouse (`WH_MOUSE_LL`, `hud_menu.rs`) intercetta il solo tasto destro sopra i widget in clic attraverso visibili (controllo di z-order: se il widget è coperto da un'altra finestra, il clic resta all'altra finestra). Il tasto destro viene soppresso per la finestra sottostante; il clic attraverso del widget è sospeso solo mentre il menu è aperto (la configurazione `clickThrough` non cambia) e ripristinato alla scelta di una voce, a un clic fuori o al cambio HUD/chiusura. Il menu si apre **solo sul widget cliccato** (eventi `emit_to` mirati + listener sul target `WebviewWindow`). Un clic sul popup del sottomenu non è considerato «fuori dal menu»: lo gestisce il popup. Nessun altro evento del mouse viene bloccato o registrato. Il menu si usa col mouse (l'hook non gestisce la tastiera; `Esc` funziona quando il popup del sottomenu ha il focus).
- **DeepSeek**: il grafico giornaliero «Consumo» si divide lo spazio extra (`--wv-extra`) e il widget non lascia più la fascia vuota in fondo (l'ultima sezione e la scheda del grafico non aggiungono margini finali: a 316×456 il grafico cresce fino a 434/434 px). Allungando il widget il grafico cresce fino a riempire l'altezza; allargandolo il contenuto scala con la larghezza e, se serve, si riduce con il `fit`. **Robustezza (2.7.0)**: l'endpoint `platform.deepseek.com/api/v0/usage/cost` può impiegare 20–40 s (misurati 21–39 s) mentre `amount` e il saldo restano rapidi; il timeout unico di 20 s faceva fallire periodicamente il refresh e lo snapshot veniva ricreato senza uso (solo saldo). Ora `amount` e `cost` hanno un timeout dedicato di 90 s; se un refresh fallisce (timeout, rete, HTTP) il backend **conserva l'ultima lettura d'uso riuscita** (`usageStale=true`, `usageFetchedUtc`) e il widget la mostra con l'avviso «dati non aggiornati · ultimo aggiornamento HH:mm» (insieme al motivo, es. «timeout della richiesta (90 s)» o «token di utilizzo non valido o scaduto»); il saldo continua ad aggiornarsi. Dopo un errore transitorio il prossimo tentativo non aspetta l'intervallo pieno: backoff 20 s, 40 s, 80 s, 160 s, 320 s, 640 s fino all'intervallo configurato (`aiRefreshMinutes`); gli errori di credenziali (token scaduto/non valido, API key non valida) non fanno retry rapido e restano segnalati finché il token non viene reincollato in Hub → AI & provider (che salva e forza subito un refresh). Resta il limite noto delle API interne DeepSeek (usage) non ufficiali e del token di sessione incollato a mano (se scade va ripreso da platform.deepseek.com; l'app non acquisisce token/cookie automaticamente).
- **Metriche estese (riferimento Argus 0.10.1)**: `showSecondary` è l'interruttore per widget («Metriche estese» in Hub → editor → Comportamento, default attivo). In Pannello/Pannello+grafici i valori extra sono nella riga del titolo **allineati a destra** (partono dal bordo destro della riga, dopo la ⓘ), senza righe o grafici aggiuntivi; in Righe/Card/Tessere sono nelle righe/tessere. **Limiti**: temperatura CPU non disponibile senza sensori kernel (Argus usa il driver PawnIO); RPM richiede SMART/ATA con privilegi amministrativi (in Argus è nel servizio privilegiato/dettagli disco) e non esiste per gli SSD NVMe → `disk.rpm` è `null`, la UI mostra «RPM n/d» con suggerimento. La temperatura disco è quella del disco fisico del volume di sistema (es. `C:`); gli altri dischi non sono mostrati. Nessun codice AGPL di Argus è stato copiato: solo elenco metriche e approccio.
- **`keepOnDesktop`/Win+D** è applicato: con «Tieni sul desktop (Win+D)» il widget resta visibile sopra il desktop quando si preme Win+D (owner = shell del desktop, come la classica). Posizione (monitor + offset area di lavoro) e dimensioni sono persistenti; il ripristino multi-monitor è verificato.
- **GPU**: solo NVIDIA via NVML; su AMD/Intel la sezione GPU mostra `n/d`.
- **Disco**: il tasso somma i volumi (possibile doppio conteggio su partizioni dello stesso disco); temperatura e RPM si riferiscono al disco fisico del volume di sistema.
- **Aggiornamenti**: attivi e firmati (vedi sopra); gli aggiornamenti automatici richiedono la 2.2.0 o successive già installate. Nessun installer MSI: l'installazione per-utente è lo script `install.ps1`; si distribuisce l'eseguibile.
- **Firma**: binario non firmato Authenticode (certificato CA non disponibile); autenticità garantita dalla firma di release P-256.
- **Localizzazione**: IT/EN per le nuove superfici; le altre lingue storiche non sono tradotte in questa iterazione.

## Sicurezza

- Chiavi e token stanno solo in `secrets.dat` (DPAPI CurrentUser + entropia); nessun `.bak`, nessuna copia in chiaro, mai restituiti al frontend (solo flag di presenza).
- La WebView2 renderizza **solo** asset locali (`rust/ui/`); tutte le richieste di rete sono nel backend Rust verso endpoint fissi HTTPS, senza redirect automatici.
- `--import-legacy` e l'auto-import al primo avvio copiano solo i JSON dei widget; le chiavi classiche si leggono solo per la migrazione una-tantum o su richiesta esplicita (DeepSeek, token di utilizzo, OpenAI, Anthropic), il file classico non viene mai modificato e gli altri file della vecchia app non vengono toccati.
- Limite dichiarato: DPAPI e ACL non isolano da malware che gira nello stesso account. Dettagli e rischi residui in [SECURITY.md](SECURITY.md) e [docs/REWRITE/05_SICUREZZA.md](docs/REWRITE/05_SICUREZZA.md).

## Struttura

```text
rust/                     applicazione 2.8.0 (Rust + Tauri 2)
  src-tauri/              backend Rust (sensori, AI, store, finestre, DWM, selftest)
  ui/                     Hub «Banco di misura» + widget + renderer condiviso
  build.ps1               check / test / build / selftest / dist
  dist/HWWidgetRs.exe     artefatto di release (+ .sha256)
docs/REWRITE/             piano, specifica, design Hub, contratto, architettura, sicurezza, verifica
src/, tests/, tools/      implementazione .NET 10 della 2.0.0, conservata come storico
```

## Documentazione

- [rust/README.md](rust/README.md) — funzionalità, build, uso, struttura e limiti dell'app Rust.
- [docs/REWRITE/00_PIANO.md](docs/REWRITE/00_PIANO.md) — analisi, scelte, piano e criteri di accettazione.
- [docs/REWRITE/04_ARCHITETTURA.md](docs/REWRITE/04_ARCHITETTURA.md) — moduli, flussi, scelte tecniche.
- [docs/REWRITE/05_SICUREZZA.md](docs/REWRITE/05_SICUREZZA.md) — modello di minaccia, controlli, rischi residui.
- [docs/REWRITE/06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md) — test, misure, screenshot e limiti delle prove.
- [CHANGELOG.md](CHANGELOG.md) — modifiche del fork.
