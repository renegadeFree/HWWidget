# 05 · Sicurezza della riscrittura Rust

## 1. Modello di minaccia (sintesi)

| Minaccia | Controllo |
|---|---|
| Furto di chiavi/token dal disco o da backup | `secrets.dat` cifrato con DPAPI CurrentUser + entropia applicativa; nessun backup; mai restituiti al frontend; mai loggati |
| Chiave API key usata come token di sessione o viceversa | Precheck: token ≥40 caratteri ASCII stampabili, diverso dalla API key; l'uso non parte se coincidono |
| Header di autenticazione inviati a host sbagliati / redirect | Endpoint fissi HTTPS; validazione host esatto; `max_redirects(0)`; 3xx = errore; header auth solo sull'host del provider |
| Risposte enormi o server lento | Limite 4 MB sul corpo; timeout globale 20 s; connessioni chiuse; nessun dump di risposte |
| Prompt/URL injection dal frontend | `open_external` accetta solo `https://platform.deepseek.com/`; comandi IPC tipizzati; config sanitizzata; CSP `default-src 'self'` |
| Hook globale del mouse per il menu in HUD | `WH_MOUSE_LL` installato dal processo dell'app per il solo tasto destro: agisce solo se il punto è dentro un widget con `clickThrough` attivo e visibile (controllo z-order); non registra né trasmette eventi, non blocca il tasto sinistro né altri tasti; sopprime solo il tasto destro sopra il widget e il relativo rilascio; il clic attraverso è sospeso solo per la durata del menu |
| Contenuti remoti nella WebView | Solo asset locali `ui/`; `connect-src` limitato a IPC; nessun caricamento di siti, cookie, WebView sul portale DeepSeek, hook JS |
| Esecuzione di codice non firmato via update | Feed fisso GitHub Releases; `update.json` firmato ECDSA P-256 verificato con chiave pubblica incorporata + SHA-256 + dimensione prima della sostituzione; anti-downgrade; URL in allowlist; `autoUpdate` disattivabile; la 2.1.0 non conteneva l'updater |
| Import legacy malevolo | Si leggono `settings*.json` nella cartella legacy (max 256 KB, JSON validato e sanitizzato) e, per le chiavi, solo `keys.dat`/`.bak` (max 128 KB) decifrabile con DPAPI nello stesso account; il contenuto è parsato come JSON tipizzato e normalizzato; nessun altro file (profili WebView, backup, ecc.) viene toccato |
| Lettura configurazione Windhawk (2.8.0) | Solo **lettura locale** e a intervalli di 2 s: elenco processi (nome `windhawk.exe`), `%ProgramData%\Windhawk\userprofile.json` (max 2 MB, JSON; solo `mods["custom-corner-radius"].disabled`) e chiave `HKLM\SOFTWARE\Windhawk\Engine\Mods\custom-corner-radius\Settings` (soli valori `radius`, `smallRadius`, `perCornerRadius`, `excludedPrograms[N]`, con `KEY_READ`). Nessuna scrittura su Windhawk/registro, nessun privilegio richiesto, nessun dato letto oltre ai raggi, nessun dato inviato o salvato: il risultato (`CornerProfile`) resta in memoria e arriva alla UI locale |
| Crash o input estremi | Sanitizzazione config (clamp, finitezza, id, colori, ordini); limiti file (256 KB settings, 64 KB prefs, 128 KB segreti); nessun panic su hardware assente (NVML/fallback) |

## 2. Segreti

- Formato file: magic `HWR1` + blob DPAPI (`CryptProtectData`, `CRYPTPROTECT_UI_FORBIDDEN`, entropia `HWWidgetRs.DPAPI.v1`).
- Posizione: `%LOCALAPPDATA%\HWWidgetRs\secrets.dat` (override `--data-dir`). Creazione directory e scrittura con `fsync`.
- Cancellazione: sovrascrittura del file prima della rimozione; nessun `.bak`.
- Verso il frontend viaggia solo `SecretsStatus` (presenza/leggibilità); i campi password non vengono precompilati; un campo vuoto mantiene il valore salvato.
- Verifica DeepSeek: `verify_deepseek` non salva; l'Hub salva solo dopo esito positivo. Il token viene normalizzato (accetta `{"value":"…"}` dalla console).
- **Import dalla versione classica**: formato nuovo `HWR1` + entropia; le chiavi classiche (`%APPDATA%\HWWidget\keys.dat`, DPAPI CurrentUser **senza** entropia) vengono lette **una sola volta** all'avvio (se il nuovo profilo non ha una chiave `sk-` valida) oppure su richiesta esplicita in **Hub → AI & provider** (`import_legacy_secrets`). Vengono letti solo i quattro campi chiave/token (DeepSeek, token di utilizzo, OpenAI, Anthropic); una chiave DeepSeek classica non `sk-` non viene importata e una chiave nuova valida non viene mai sovrascritta; il token nuovo non viene sostituito. Il flag `legacyKeysImported` in `preferences.json` impedisce che una cancellazione dei segreti dall'Hub faccia risuscitare le chiavi classiche. Il file classico non viene modificato.
- Limite dichiarato: DPAPI protegge da altri utenti e da copie del file, non da malware che gira nello stesso account Windows.

## 3. Rete (backend Rust)

- Endpoint: `api.deepseek.com/user/balance`, `platform.deepseek.com/api/v0/usage/amount|cost`, `api.openai.com/v1/organization/costs`, `api.anthropic.com/v1/organizations/cost_report`.
- `validate_http_endpoint`: solo HTTPS assoluto, host esatto, niente userinfo/porta non predefinita/frammento.
- Client `ureq 3.6.1` (native-tls/schannel): `max_redirects(0)`, `https_only(true)`, `http_status_as_error(false)`, `timeout_global` 20 s (90 s solo per `usage/amount` e `usage/cost` di platform.deepseek.com, endpoint lento: dalla 2.7.0, `USAGE_TIMEOUT_SECS`), UA `HWWidgetRs/2.1`, corpo limitato a 4 MB; un 3xx è riportato come errore.
- Messaggi d'errore fissi e senza corpo/segreti; nessun salvataggio di risposte su disco o log.
- Robustezza DeepSeek (2.7.0): un refresh fallito conserva in memoria l'ultima lettura d'uso riuscita (`usageStale`) e ritenta con backoff; nessun nuovo dato raccolto o inviato, nessuna richiesta aggiuntiva a provider diversi da quelli già configurati, nessuna acquisizione automatica di token/cookie (il token di sessione resta manuale).
- Finestra «Consumo» DeepSeek (2.8.1): nei primi 6 giorni del mese vengono lette anche `usage/amount` e `usage/cost` del mese precedente, sugli stessi endpoint HTTPS, con lo stesso token e timeout di 20 s (best-effort), al solo fine di completare il grafico degli ultimi 7 giorni; nessun nuovo host, nessun dato aggiuntivo raccolto/inviato, nessun log.
- OpenAI riceve solo `Authorization: Bearer`; Anthropic solo `x-api-key` + `anthropic-version`; DeepSeek platform solo il token di sessione; nessun header di autenticazione su altri host.
- Scansione log CLI: solo percorso utente, limiti di file (3000), coda (2 MB), profondità (6), età (7/30 giorni), esclusione reparse point; nessun contenuto oltre ai conteggi.
- URL esterno: unico `https://platform.deepseek.com/` aperto con `ShellExecuteW`; nessun URL arbitrario.

## 4. WebView e IPC

- `frontendDist: ../ui`; nessun server di sviluppo, nessuna risorsa remota, nessun webfont.
- CSP: `default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; font-src 'self'; connect-src 'self' ipc: http://ipc.localhost`.
- `capabilities/default.json`: solo `core:default` e `core:window:allow-start-dragging`; nessun plugin di rete o filesystem esposto alla UI.
- Comandi IPC in allowlist in `main.rs`; input validato nel backend (id widget, config sanitarizzata, URL fisso, limiti testo appunti, segreti normalizzati).
- La WebView non carica mai `platform.deepseek.com` né altri siti: il token si incolla manualmente; nessun cookie/profilo WebView usato per l'autenticazione.

## 5. Dati locali

- Dati in `%LOCALAPPDATA%\HWWidgetRs`: `widgets\settings*.json`, `preferences.json`, `secrets.dat`, `reports\`. Isolati da `%LOCALAPPDATA%\HWWidgetNext` e `%APPDATA%\HWWidget`.
- Scrittura atomica: temp nella stessa cartella + `MoveFileExW(REPLACE_EXISTING | WRITE_THROUGH)`; backup `.bak` solo per le impostazioni; file segreti esclusi.
- Letture con limiti di dimensione; JSON non valido → fallback `.bak` (widget) o default (preferenze), con avviso in `bootstrap.warnings`.
- Import automatico al primo avvio: solo se il profilo `%LOCALAPPDATA%\HWWidgetRs` è nuovo (né `preferences.json` né `widgets/`), vengono letti i `settings*.json` di `%APPDATA%\HWWidget` con lo stesso percorso sanitizzato di `--import-legacy`; chiavi (`keys.dat`), backup, preferenze e profili non vengono letti né copiati. Un profilo esistente non viene mai sovrascritto.
- Nessuna telemetria, nessun analytics, nessun log di rete o di segreti.
- **Angoli arrotondati (2.8.0)**: `corners.rs` legge solo lo stato locale di Windhawk descritto nella tabella sopra; `HWWidgetRs.exe` non modifica il registro né i file di Windhawk e non richiede privilegi amministrativi. `preferences.json` contiene in più `widgetCornerRadius` (-1 o 0..40), `settings*.json` può contenere `cornerRadius` (null o 0..40): sono pixel di raggio, nessun dato sensibile. Il rilevamento avviene anche in `--selftest`/avvio tramite `AppState::new` (sola lettura, fallback silenzioso a Windows 8/4 se qualcosa non è leggibile).

## 6. Avvio, tray, HUD, autostart

- Autostart: HKCU `Software\Microsoft\Windows\CurrentVersion\Run\HWWidgetRs`, valore quotato con il percorso dell'eseguibile; nessun privilegio admin.
- Single instance: plugin Tauri; la seconda istanza chiede all'istanza attiva di mostrare l'Hub.
- HUD: stato per widget in `config.clickThrough`; `set_ignore_cursor_events` sulla singola finestra quando il valore cambia; hotkey globale `Ctrl+Alt+H` con fallback `Ctrl+Shift+H` che inverte tutti i widget aperti (come `ToggleHudAll` classico); tray e `set_hud` impostano tutti; il menu contestuale toggla solo il widget corrente. Stile finestra `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` come la classica, riapplicato sul thread del ciclo eventi perché Tauri/tao riscrive l'exstyle. `keepOnDesktop` imposta l'owner sul desktop shell (`Progman`/`WorkerW`, come la classica): il widget resta visibile con Win+D.
- Menu in HUD: con `clickThrough` attivo il tasto destro è gestito da `hud_menu.rs` (hook `WH_MOUSE_LL` in un thread dedicato con message loop). L'hook controlla solo i widget con `clickThrough` attivo: rettangolo della finestra, `IsWindowVisible`, z-order rispetto alla finestra che riceverebbe il clic (`WindowFromPoint` + `GetAncestor` + `EnumWindows`: se il widget è coperto, non interviene); sopprime il solo tasto destro (e il suo rilascio) sopra il widget visibile, sospende il clic attraverso del widget per la durata del menu e lo ripristina alla chiusura; un clic fuori dal widget chiude il menu. Gli eventi di finestra (`hud-menu-open`, `hud-menu-close`, `fit-request`, `backdrop-applied`) sono mirati al solo `widget-<id>` con `emit_to(EventTarget::webview_window(...))` e i listener JS sono registrati sul target `WebviewWindow` del proprio widget: il menu si apre solo sul widget cliccato (l'`emit` generico di Tauri 2 raggiungerebbe tutti i widget). La configurazione `clickThrough` non viene modificata; lo stato del menu è in memoria (`AppState.hud_menu`, `OPEN_HWND`). Nessun dato del mouse viene salvato o inviato altrove. Il menu resta usabile solo col mouse (nessun hook tastiera). Il popup del sottomenu (`widget-submenu`, `ui/submenu.html` + `submenu.js`) è una finestra locale della stessa app, trasparente, senza decorazioni e `NOACTIVATE`, che carica solo asset locali con la stessa CSP; `submenu_contains` fa sì che un clic al suo interno non sia trattato come «fuori dal menu» dall'hook (che continua a non sopprimere né registrare altro). I comandi `submenu_*` accettano solo dati in memoria (voci, ancoraggio, indice, `seq`) e li inoltrano al widget proprietario con `emit_to` mirato; il popup non esegue azioni da sé (manda solo l'indice scelto). Nessun file, rete o segreto aggiuntivo.
- Letture sensori aggiuntive (2.5.0), tutte in sola lettura e senza privilegi amministrativi: contatore PDH `\Energy Meter(*)\Power` (potenza CPU, query in lettura) e `IOCTL_STORAGE_QUERY_PROPERTY` `StorageDeviceTemperatureProperty` su `\\.\PhysicalDrive<N>` (apertura con accesso 0, condivisione lettura/scrittura, solo query; il numero N viene dal volume di sistema). Nessuna scrittura su disco, nessun driver, nessun servizio: SMART/RPM (che richiederebbero privilegi, come in Argus) non vengono richiesti; la temperatura CPU (sensori kernel, driver PawnIO in Argus) non viene letta. Nessun codice di Argus (AGPL-3.0) è stato incorporato.
- Chiusura Hub: nel tray (non termina); uscita esplicita dal tray/Impostazioni.

## 7. Aggiornamenti e supply chain

- **Aggiornamenti automatici firmati** (attivi, disattivabili da Hub → Impostazioni): feed fisso `https://api.github.com/repos/renegadeFree/HWWidget/releases/latest` (nessun token, solo lettura pubblica); ogni URL — feed, asset e ogni redirect (max 5) — deve essere HTTPS e su host in allowlist (`api.github.com`, `github.com`, `objects.githubusercontent.com`, `release-assets.githubusercontent.com`, `raw.githubusercontent.com`), con porta predefinita e senza userinfo; timeout complessivi (20 s JSON, 120 s exe), limiti 1 MB release JSON / 256 KB manifest / 64 MB exe. Il manifest `update.json` è accettato solo se `schema=1`, versione semver stretta, `asset=HWWidgetRs.exe`, `sha256`/`signature` in hex; la firma **ECDSA P-256/SHA-256** sulla stringa canonica (`hwwidget-update-v1\nversion\nsha256\nsize\nasset`) è verificata con CNG (`bcrypt.dll`) contro la chiave pubblica incorporata in `update.rs`; poi si controllano `size` e SHA-256 del file scaricato e che la versione sia strettamente più nuova (niente downgrade). Solo allora l'exe viene scritto in `HWWidgetRs.new.exe` nella cartella dell'eseguibile, verificato di nuovo, messo al posto del corrente (che diventa `HWWidgetRs.old.exe`, rimosso all'avvio) e l'app riparte. Errori, HTTP non-2xx, hash o firma non validi → nessuna installazione, stato `error` in UI. `HWWIDGET_UPDATE_FEED` consente un feed di prova locale (HTTP solo su loopback) o alternativo, sempre con firma obbligatoria: non permette di installare nulla che non sia firmato dalla chiave del progetto.
- **Chiave di firma**: privata ECDSA P-256 PKCS#8 in `%USERPROFILE%\.hwwidget\release-key.pem` (fuori dal repository; ACL ristretta all'utente; copia `release-key.backup.pem`), usata solo dallo script `scripts/sign-release.ps1`. Pubblica incorporata in `update.rs` (X/Y; fingerprint `48b1f8e74872246a3748177bc5c4a0b14603884889617a2398cce5ce44a39c6d`). Se la privata viene persa, le installazioni esistenti non accettano più aggiornamenti firmati con una chiave nuova (serve reinstallare). `-NewKey` rigenera la coppia e va accompagnato dall'aggiornamento della pubblica in `update.rs` e da una nuova release.
- Dipendenze fissate in `Cargo.lock`; `cargo-platform` bloccato a 0.3.3 per Rust 1.92. `cargo audit`/SBOM non eseguiti in questa iterazione.
- Binario non firmato Authenticode (nessun certificato CA disponibile: l'unico certificato code-signing nel magazzino utente è scaduto nel 2024); l'autenticità degli aggiornamenti è garantita dalla firma di release P-256. Per eliminare l'avviso SmartScreen serve un certificato CA (OV/EV) e `signtool`.

## 8. Rischi residui

- WebView2 è una superficie aggiuntiva rispetto a un'app interamente nativa; mitigata da asset locali, CSP rigida e nessuna API di rete esposta.
- DPAPI non protegge da codice malevolo nello stesso account.
- Le API interne DeepSeek non sono ufficiali e possono cambiare; il parser fail-closed mostra `n/d` con stato leggibile.
- Le chiavi admin OpenAI/Anthropic hanno privilegi elevati: usarle solo se necessari e cancellarle quando non servono.
- `--import-legacy` legge JSON di un'altra app: contenuto trattato come non fidato, sanitizzato, con limiti di dimensione.
- Il feed di aggiornamento dipende da GitHub (disponibilità e rate limit 60 req/h per IP senza token, 1 richiesta per controllo): un 403 viene mostrato come errore e ritentato al ciclo successivo. La chiave di firma privata è un segreto operativo: se compromessa, va ruotata con una nuova release firmata con la nuova chiave (e reinstallazione manuale).
