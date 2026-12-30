# 06 · Verifica della riscrittura Rust

## 1. Ambiente di prova

- Windows 11 x64, schermo 3440×1440 (100%), AMD Ryzen 9 7900X3D (12 core / 24 thread), 63,1 GB RAM, NVIDIA GeForce RTX 3080 Ti 12 GB, WebView2 Runtime 159.0.4402.78.
- Rust 1.92.0 (toolchain `stable-x86_64-pc-windows-msvc`), Tauri 2.13.1, `sysinfo 0.38.4`, `nvml-wrapper 0.13.0`, `ureq 3.6.1` (native-tls), `sha2 0.11.3`; verifica firma con CNG (`bcrypt.dll`).
- Build 2.2.0: `rust\build.ps1 -Target all` → 57 test + release + selftest. Artefatto: `rust\dist\HWWidgetRs.exe` (5.211.648 byte, SHA-256 `420bb28d8facc5bf334e308dc14f1e128213c7e133819ac754b1ae2f9fe61089`), `dist\update.json` firmato (ECDSA P-256, fingerprint chiave `48b1f8e74872246a3748177bc5c4a0b14603884889617a2398cce5ce44a39c6d`), `dist\HWWidgetRs.exe.sha256`.
- Prove interattive su copie del profilo reale in `%TEMP%` (`--data-dir`) e, dopo l'installazione richiesta dall'utente, sul profilo reale `%LOCALAPPDATA%\HWWidgetRs` con il binario installato in `%LOCALAPPDATA%\Programs\HWWidgetRs\HWWidgetRs.exe`. Il profilo classico `%APPDATA%\HWWidget` è stato solo letto (date invariate). L'e2e dell'updater ha usato un feed locale (`HWWIDGET_UPDATE_FEED`) con un build di prova 2.2.1 firmato, poi rimosso e sostituito con la 2.2.0 ufficiale.

## 2. Test automatici

| Suite | Comando | Esito |
|---|---|---|
| Test unitari Rust (modello, store, DPAPI, percorsi, autostart, sensori, AI/DeepSeek/costi/log CLI, updater: firma ECDSA P-256, manifest, versioni, URL allowlist, stage-swap, download loopback) | `cargo test --bin hwwidget` | **57 passati, 0 falliti** |
| Selftest offline dell'eseguibile | `HWWidgetRs.exe --selftest` | **13 ok, 0 falliti** (preset, sanitizzazione, store+backup, preferenze, DPAPI, token) |
| Harness headless Hub (mock Tauri + renderer reale) | sviluppo, non incluso nel repo | **45 PASS / 0 FAIL**, 0 errori JS; 1120×760 e 900×620, dark/light, IT/EN, 125% |
| Harness headless widget (mock bridge) | sviluppo, non incluso nel repo | 5 layout dark/light, popup, menu, resize, fit, temi, AI/budget, 140–1200 px: **92 check OK** |

## 3. Prove funzionali sul binario reale

Tutte le voci seguenti sono state eseguite sul binario Tauri con WebView2 reale, pilotando l'interfaccia via CDP/IPC e osservando i file in `--data-dir`.

| Area | Azione | Esito |
|---|---|---|
| CLI | `--version`, `--help`, `--selftest`, `--import-legacy` | output corretto; exit 0; selftest 13/13 |
| Import legacy | cartella con `settings.json` + `settings-oldcpu.json` (formato vecchio) | 2 importati, 0 saltati; chiavi/backup non letti |
| Istanza singola | seconda esecuzione con stesso `--data-dir` e `--hub` | la seconda istanza esce con codice 0; resta un solo processo |
| Sensori reali | snapshot dal vivo | CPU 24 core @ 4401 MHz (Ryzen 9 7900X3D), GPU RTX 3080 Ti 40% · 3,14/12,0 GB · 52 °C · 54,3 W, RAM 31,66/63,11 GB · 6000 MT/s, rete Wi-Fi 2,88 Gbps, disco e rete con tassi reali; 10 serie storiche popolate (59 campioni ciascuna) |
| Hub — Plancia | apertura, KPI live, palco 1:1, canali, provider AI | resa corretta; screenshot `hub-plancia.png` |
| Hub — Aggiungi | creazione preset CPU | `settings-cpu.json` creato, finestra `widget.html?id=cpu`, toast «Widget “CPU” creato», nessun blocco del bridge |
| Hub — Editor | cambio layout a Pannello+grafici, toggle Rete, colore CPU `#FF7AC6`, stile Linea, durata 180 s e 300 s | tutti persistiti su disco e applicati in live alla finestra widget |
| Hub — Adatta altezza | `widget-fit` su CPU (366×428) | altezza ridotta a 185 px, configurazione e finestra allineate |
| Hub — Duplica | duplicazione CPU | creato `cpu-2` («CPU copia»), navigazione sul nuovo widget, finestra aperta |
| Hub — Chiudi/Riapri | chiusura con modale + riapertura da Impostazioni → Manutenzione | `closed=true` poi `false`; elenco «Widget chiusi» e pulsante Riapri funzionanti |
| Hub — Aspetto | tema Chiaro, accento Verde, scala 110% | preferenze salvate, CSS aggiornato, nessun overflow orizzontale; screenshot `hub-plancia-chiaro.png` |
| Hub — Lingua | Italiano → English → Italiano | titoli, rottaia e pagine tradotti; preferenza salvata |
| Hub — AI/DPAPI | salvataggio chiave fittizia DeepSeek | `secrets.dat` creato (cifrato, nessun valore in chiaro), campo password svuotato, stato «Salvata», toast |
| Hub — AI/verifica | verifica con API key e token fittizi | trasporto HTTPS reale verso `api.deepseek.com`; 401 mappato in «API key DeepSeek non valida o non autorizzata»; token non valido non salvato; toast d'errore |
| Hub — Cancella chiavi | conferma modale | `secrets.dat` rimosso, stato «Non configurato» |
| Impostazioni — autostart | attiva/disattiva | valore HKCU `Run\HWWidgetRs` creato e rimosso; preferenza coerente |
| Widget — menu contestuale | tasto destro sul widget | menu con Porta in primo piano, Adatta altezza, Layout, Grafica, Tema, HUD, Hub, Chiudi; si chiude cliccando fuori o su una voce; `Esc` non raggiunge il widget (finestra `NOACTIVATE` come la classica) |
| Widget — ridimensionamento | trascinamento fisico della maniglia (con `WS_EX_NOACTIVATE`) | 360×182 → 408×218; drag del corpo +48,+24; `GetForegroundWindow != hwnd`; configurazione salvata (408×218, offset 2448,141, monitor `\\.\DISPLAY1`) |
| Widget — riempimento al resize | widget Righe 3 elementi a 360×500, 800×600, 360×80 | 360×500: `contentH=478=avail`, `--wv-extra=133.33px`, 3 grafici da 159 px; 800×600: extra 166.67 px, grafici 364×193; 360×80: `fit=0.644`, `contentH=58=avail`, nessun overflow; screenshot `widget-rows-resized.png` |
| Colori per layout | stesso widget con `colors.cpu=#5CD66E` in Righe e in Pannello+grafici | Righe: grafico viola di default `#A78BFA`; Pannello+grafici: verde `#5CD66E` (come `WidgetView.cs` classico) |
| Primo avvio — auto-import | profilo TEMP nuovo (`--data-dir`), `%APPDATA%\HWWidget` reale in sola lettura | 5 widget importati (`main` 326×1003 `panelgraph` blur, `colors` `#5CD66E/#4CC2FF/#FF7AC6`, `clickThrough=true`; `w4` 324×481); `main` e `w4` aperti su `\\.\DISPLAY2` da monitor+offset (15,14; x negative), `w2/w3/w5` chiusi; file legacy non modificati |
| Angoli e bordo | cattura nativa a schermo dei widget importati | angoli arrotondati senza bordo quadro; exstyle `0x80c01b0` (`TOOLWINDOW|NOACTIVATE|LAYERED|TRANSPARENT`); dopo clic fisico e dopo hotkey resta `NOACTIVATE|TOOLWINDOW`, il widget non diventa finestra attiva; screenshot `widget-deepseek-nativo.png`, `widget-legacy-colori.png` |
| Widget — HUD per widget | `Ctrl+Alt+H` due volte; menu contestuale; `WindowFromPoint` | hotkey inverte `clickThrough` di tutti i widget aperti (main/w4/tutto); classe `.hud` per widget; exstyle `0x8040190` fuori HUD e `0x80c01b8` in HUD (bits `NOACTIVATE|TOOLWINDOW` sempre presenti); in HUD `WindowFromPoint` restituisce il desktop (`SysListView32`/FolderView), fuori HUD la WebView; il menu contestuale toggla solo `main` |
| Hub — 900×620 | ridimensionamento finestra | rottaia 64 px icon-only, KPI 2×2, griglia a colonna singola, `overflowX=false`; screenshot `hub-plancia-900.png` |
| Sicurezza WebView | audit rete CDP della pagina Hub | solo asset locali + IPC; nessuna richiesta esterna; favicon locale (nessun 500) |
| **Widget — sblocco e interazione fisica (2.2.0)** | copia del profilo reale (`main` 326×580 con `locked=true` ereditato); tasto destro fisico; clic sulla voce «Blocca posizione e dimensioni»; drag e resize fisici | menu con «Blocca posizione e dimensioni» (✓), sottomenu Posizione (Sempre in primo piano, Tieni sul desktop (Win+D) ✓, Reimposta posizione), HUD, Apri Hub, Chiudi widget; clic sulla voce → `locked=false`, maniglia visibile; drag corpo +50,+25; bordo destro +40; angolo basso-destra +30,+25; bordo sinistro −30 (x −30, w +30); bordo superiore −20 (y −20, h +20); config salvata coerente (monitor + offset); screenshot `widget-menu-posizione.png` |
| **Tieni sul desktop (2.2.0)** | widget con `keepOnDesktop=true`; `Win+D` fisico | owner = `Progman` (desktop shell, come `SetDesktopOwner` classico); dopo Win+D entrambi i widget restano visibili sopra il desktop (`IsWindowVisible=true`, screenshot `widget-keep-on-desktop.png`); un secondo Win+D ripristina le finestre |
| **DeepSeek — chiave API non valida (2.2.0)** | profilo reale: token di utilizzo valido e «Chiave API» = UUID di 36 caratteri (`…e845`) | uso letto regolarmente (Oggi/Mese, modelli, grafico); `GET /user/balance` → 401 `api key ****e845 is invalid`; nel widget «Saldo n/d» con hint «deve iniziare con «sk-»…» (screenshot `widget-deepseek-hint.png`); nel Hub stato «Saldo non letto»; `verify_deepseek`/salvataggio bloccati lato Hub per valori senza prefisso `sk-`; resta all'utente creare una API key `sk-…` in platform.deepseek.com → API keys |
| **Aggiornamenti — controllo GitHub (2.2.0)** | «Controlla ora»/scheduler su `releases/latest` | prima della pubblicazione 2.2.0: errore chiaro «asset update.json mancante nella release» (la latest era la 2.1.0); dopo la pubblicazione della 2.2.0: `latest=v2.2.0`, stato «Aggiornato: v2.2.0 è l'ultima versione.» (screenshot `hub-aggiornamenti.png`) |
| **Aggiornamenti — e2e firmato** | 2.2.0 installata + feed locale `http://127.0.0.1:8765/latest.json` con build di prova 2.2.1 firmato (stessa chiave P-256, `sha256 3c7886c1…`) | a ~t+10,7 s l'exe installato passa da `420bb28d…` a `3c7886c1…`, nuovo processo (PID 46076), app riavviata (widget + Hub attivi), `HWWidgetRs.old.exe` rimosso; `--version` → `HW Widget Rs 2.2.1 (Rust + Tauri 2)`; firma manomessa/hash errato rifiutati (test unitari + prova sul manifest); poi reinstallata la 2.2.0 ufficiale |
| **Installazione per-utente (2.2.0)** | `rust\scripts\install.ps1` | copiato in `%LOCALAPPDATA%\Programs\HWWidgetRs\HWWidgetRs.exe` (SHA `420bb28d…`), collegamento `Start Menu\Programs\HW Widget Rs.lnk`, autostart `HKCU\...\Run\HWWidgetRs` aggiornato al nuovo percorso; app avviata dal percorso installato; profilo reale e segreti preservati |

## 4. Evidenze visive

Screenshot in [`screenshots/`](screenshots):

- Hub (1120×760): [`hub-plancia.png`](screenshots/hub-plancia.png), [`hub-widget-editor.png`](screenshots/hub-widget-editor.png), [`hub-aggiungi.png`](screenshots/hub-aggiungi.png), [`hub-aspetto.png`](screenshots/hub-aspetto.png), [`hub-ai.png`](screenshots/hub-ai.png), [`hub-impostazioni.png`](screenshots/hub-impostazioni.png).
- Hub chiaro e 900×620: [`hub-plancia-chiaro.png`](screenshots/hub-plancia-chiaro.png), [`hub-plancia-900.png`](screenshots/hub-plancia-900.png).
- Widget: [`widget-rows.png`](screenshots/widget-rows.png), [`widget-cards.png`](screenshots/widget-cards.png), [`widget-tiles.png`](screenshots/widget-tiles.png), [`widget-panel.png`](screenshots/widget-panel.png), [`widget-panelgraph.png`](screenshots/widget-panelgraph.png), [`widget-deepseek.png`](screenshots/widget-deepseek.png).
- Widget reali importati dalla versione classica (catture native a schermo, con blur DWM): [`widget-legacy-colori.png`](screenshots/widget-legacy-colori.png) (CPU/GPU/RAM con colori personalizzati `#5CD66E/#4CC2FF/#FF7AC6`, grafici che riempiono l'altezza), [`widget-deepseek-nativo.png`](screenshots/widget-deepseek-nativo.png) (angoli arrotondati, nessun bordo quadro), [`desktop-legacy-import.png`](screenshots/desktop-legacy-import.png) (entrambi i widget sul secondo monitor). Ridimensionamento: [`widget-rows-resized.png`](screenshots/widget-rows-resized.png) (360×500, 3 grafici da 159 px, nessuno spazio vuoto).
- 2.2.0: [`widget-menu-posizione.png`](screenshots/widget-menu-posizione.png) (menu contestuale con «Blocca posizione e dimensioni» e sottomenu Posizione), [`widget-keep-on-desktop.png`](screenshots/widget-keep-on-desktop.png) (dopo Win+D i widget restano sul desktop), [`widget-deepseek-hint.png`](screenshots/widget-deepseek-hint.png) (Saldo `n/d` con il motivo), [`hub-aggiornamenti.png`](screenshots/hub-aggiornamenti.png) (Hub → Impostazioni → Aggiornamenti).

Nota: gli screenshot dei widget in tema pieno sono catturati dalla WebView con «Pannello pieno» e opacità 100% per rendere confrontabili colori e grafici (la cattura CDP non include il blur DWM); le catture `widget-legacy-colori.png`, `widget-deepseek-nativo.png`, `desktop-legacy-import.png` sono invece catture native dello schermo (includono Acrylic/blur e angoli DWM). Il vetro Acrylic/Mica è stato verificato a schermo sul binario (`backdropApplied=true`); il guscio dell'Hub è opaco per progetto.

## 5. Limiti delle prove e cose non verificate

- **Credenziali DeepSeek**: sul profilo reale il token di utilizzo funziona (uso, costi, modelli e grafico giornaliero reali); la «Chiave API DeepSeek» salvata è però un UUID (36 caratteri) e `api.deepseek.com/user/balance` la rifiuta con 401 `api key ****e845 is invalid`: il saldo resta `n/d` finché l'utente non inserisce una API key `sk-…` creata su platform.deepseek.com → API keys. OpenAI/Anthropic non configurati; i loro parser sono coperti dai test. Le API interne DeepSeek non sono ufficiali e possono cambiare.
- **Tray**: icona e menu vengono creati senza errori all'avvio; il clic fisico sul tray e il doppio clic non sono stati automatizzati in questa sessione. Hotkey globale, HUD e chiusura nel tray sono verificati.
- **Vetro/DWM**: il blur Acrylic/Mica si vede solo a schermo (non nelle catture CDP); verificato con catture native (angoli arrotondati, `backdropApplied=true`; il vecchio rettangolo Acrylic dietro gli angoli è risolto dal chrome DWM). Resta un limite estetico: quando un click dà il focus alla WebView2, Windows disegna il **bordo accento** (arancione su questo PC) come contorno sottile lungo il perimetro arrotondato; in HUD/clic attraverso non compare. Tentativi di soppressione (sottoclasse WndProc su `WM_NCACTIVATE`/`WM_ACTIVATE`/`WM_MOUSEACTIVATE`, `SetWindowRgn`, `DWMWA_BORDER_COLOR`) non hanno effetto perché il bordo è disegnato da DWM per la finestra attiva; si è scelto di non lasciare hack rischiosi. `WS_EX_NOACTIVATE` come la classica: menu contestuale col mouse; `Esc`/tastiera non raggiungono la finestra del widget.
- **DPI/High Contrast**: provati scala UI 90–125% e finestra 900×620; non testati display con DPI misti, modalità Contrasto elevato o lettore di schermo reale.
- **Hardware**: GPU solo NVIDIA via NVML; engine per-engine e core via PDH non portati (core da sysinfo); il tasso disco somma i volumi e può duplicare l'IO su partizioni dello stesso disco. Su AMD/Intel la sezione GPU mostra `n/d`.
- **Comportamento**: `keepOnDesktop` (Win+D) è applicato (owner sul desktop shell, verificato con Win+D fisico); posizione e dimensioni sono persistite per monitor + offset relativo all'area di lavoro (ripristino multi-monitor verificato su `\\.\DISPLAY2`); aggiornamenti automatici firmati inclusi; nessun installer MSI (script `install.ps1` per-utente); localizzazione IT/EN per le nuove superfici, messaggi backend in italiano.
- **Aggiornamenti**: la 2.2.0 va installata manualmente una volta (la 2.1.0 non contiene l'updater). Il percorso reale GitHub è stato verificato per il controllo (`releases/latest` → `v2.2.0` → `up_to_date`); il download con redirect GitHub → `objects.githubusercontent.com`/`release-assets.githubusercontent.com` è coperto dall'allowlist, dai test unitari su redirect/allowlist e dall'e2e con feed locale (firma P-256 + SHA-256 + stage-swap + riavvio). Non è stato pubblicato un secondo rilascio pubblico solo per provare l'aggiornamento. La chiave privata di firma va custodita: se persa, le installazioni esistenti non accettano una chiave nuova (serve reinstallare).
- **Import automatico**: avviene solo su profilo nuovo; la verifica ha usato un profilo TEMP con i dati reali di `%APPDATA%\HWWidget` in sola lettura. Se l'utente aveva già creato widget propri nel nuovo profilo, nessuna migrazione viene forzata (usare `--import-legacy`).
- **Firma**: binario non firmato Authenticode: nessun certificato CA disponibile (l'unico certificato code-signing nel magazzino utente, `CN=samue`, è scaduto il 22/08/2024). La build è autenticata dalla firma di release ECDSA P-256 verificata dall'updater; chi scarica a mano non ha la garanzia del publisher SmartScreen (per quella serve un certificato OV/EV + `signtool`).

## 6. Riproduzione

```powershell
cd rust
.\build.ps1 -Target all          # test + release + selftest
.\scripts\sign-release.ps1 -Exe dist\HWWidgetRs.exe -Version X.Y.Z -Notes "…"   # update.json + sha256 firmati
.\scripts\install.ps1            # installa in %LOCALAPPDATA%\Programs\HWWidgetRs (Start, autostart) e avvia
.\scripts\publish-release.ps1 -Version X.Y.Z -NotesFile note.md                 # release GitHub con asset e latest
# demo isolata:
.\dist\HWWidgetRs.exe --hub --data-dir "$env:TEMP\hw-demo"
# test updater con feed locale: $env:HWWIDGET_UPDATE_FEED = "http://127.0.0.1:8765/latest.json"
```

Per l'audit con WebView2 devtools: impostare `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9222` prima dell'avvio; l'app non abilita il debug remoto di default.
