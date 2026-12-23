# HW Widget Next — piano d'azione

## 1. Obiettivo e perimetro

Riscrivere da zero HW Widget in un fork locale, mantenendo idea, funzione e aspetto della
versione in esecuzione sul desktop, con priorità a sicurezza e prestazioni.

- **Fork**: ramo Git `fork/hwwidget-next`, creato da `main` (tag `v1.2.4`). `main` e il
  programma installato dall'utente non vengono modificati.
- **Prodotto**: `HW Widget Next` 2.0.0, assembly `HWWidgetNext`.
- **Isolamento**: dati in `%LOCALAPPDATA%\HWWidgetNext`, installazione in
  `%LOCALAPPDATA%\Programs\HWWidgetNext`, mutex/evento e chiave di avvio proprie. Vecchio e
  nuovo possono coesistere; il fork non tocca `%APPDATA%\HWWidget`, il registro `HWWidget`
  né l'installazione esistente.
- **Cosa si preserva**: i cinque layout, i grafici e i loro stili, i colori, la tipografia,
  i materiali DWM, l'Hub in stile Impostazioni di Windows, i menu, il tray, i dettagli a
  comparsa, DeepSeek, la sezione AI, il multi-monitor, l'HUD, l'avvio con Windows,
  l'installer e le scorciatoie.
- **Cosa cambia per sicurezza**: niente WebView2 né raccolta automatica della sessione
  DeepSeek; token di utilizzo solo inserito a mano e verificato; aggiornamento automatico
  spento salvo canale firmato configurato in build; niente dump in `%TEMP%`; niente
  dipendenze NuGet di terze parti; .NET 10 LTS.

## 2. Analisi della versione esistente

### 2.1 Mappa funzionale

| Area | Implementazione attuale | Note |
|---|---|---|
| Finestre widget | `MainWindow.xaml(.cs)` | WPF, senza cornice, DPI per-monitor, posizione fisica per monitor, resize manuale, owner desktop, click-through |
| Dati | `Sensors.cs` | CPU `GetSystemTimes`, GPU NVML device 0, RAM `GlobalMemoryStatusEx`, disco PDH, rete `GetIfTable2`; WMI per nome/clock CPU e velocità RAM; PDH per core e GPU engine |
| Grafici | `Sparkline.cs` | ring buffer da 1200 campioni, area/linea/barre; gradiente, dissolvenza laterale, auto-scala |
| Widget | `WidgetView.cs` (~1500 righe) | `rows`, `cards`, `tiles`, `panel`, `panelgraph`; dettagli; blocco AI; widget DeepSeek |
| Configurazione | `WidgetConfig.cs` | un JSON per widget, clamp, `.bak`, migrazione schema 1 |
| Hub | `ControlHub.cs`, `HubTheme.cs`, `MenuStyles.cs` | shell 980×720, pagine aggiungi/widget/app, ~70 controlli |
| AI | `AiUsage.cs` | DeepSeek saldo + uso; OpenAI/Anthropic costi; budget; log CLI Codex/Claude |
| DeepSeek | `DeepSeekLogin.cs`, `AiUsage.cs` | saldo da API ufficiale; token/richieste/cache/costi da API interne; WebView2 per catturare `localStorage.userToken` e header `Authorization` |
| Shell | `Program.cs`, `AppController.cs` | istanza singola, tray, hotkey `Ctrl+Alt+H`, autostart HKCU, preset |
| Aggiornamenti | `Updater.cs`, `UpdateWindow.cs`, `Setup/` | GitHub release, hash facoltativo, installer embedded |
| Test | `SelfTest.cs` | test live con rete, registro, finestre e file in `%TEMP%` |

### 2.2 Difetti funzionali/prestazionali rilevati

1. Tutto il campionamento gira sul thread UI con `DispatcherTimer`; WMI sincrono all'avvio.
2. Core CPU, engine GPU e volumi vengono letti a ogni tick anche senza popup aperti.
3. `WidgetView` viene ricostruita più volte a ogni modifica e a ogni resize; il popup dettagli
   viene ricreato a ogni campione; i pennelli vengono allocati nel render.
4. Lo stile "Scalini" non è implementato; Rete/Disco nei layout `rows/cards/tiles` sono
   saturati a 100 B/s; i preset CPU/GPU/RAM/Rete/CPU+GPU lasciano acceso il Disco.
5. Tema chiaro incompleto; localizzazione parziale (14 lingue solo su ~57 chiavi); menu non
   tradotti; accessibilità scarsa sui pulsanti-icona; controlli che si sovrappongono a
   finestre strette; stato non coerente fra menu, hub e preset.
6. Semantica AI incoerente: budget DeepSeek inutilizzato, "mese" = 30 giorni, provider
   disattivati che ricadono su DeepSeek, `UsageOk` fail-open, token == API key non testato.
7. `Delete()` lascia `.bak`; campi stringa/null non sanati; `ApplyConfig()` non sanitizza.
8. Nessun test offline deterministico: il self-test dipende da rete, chiavi reali, registro,
   schermo e lascia file in `%TEMP%`.

### 2.3 Audit di sicurezza

| ID | Gravità | Problema | Contromisura nel fork |
|---|---|---|---|
| A1 | Alta | Update non autenticato: hash facoltativo sulla stessa release, nessuna firma, URL/redirect non vincolati, esecuzione da `%TEMP%` con nome prevedibile, `--update-silent` | Manifest JSON firmato ECDSA P-256 con chiave pubblica incorporata; SHA-256 e dimensione obbligatori; solo HTTPS, host esatto, nessun redirect cross-host; file esclusivo in directory per-utente casuale; verifica su stream prima dell'esecuzione; aggiornamento disattivato se il canale non è configurato in build; rimosso `--update-silent` |
| A2 | Alta | WebView2 persistente + hook JS su tutti i `*.deepseek.com` intercetta `Authorization` e `localStorage.userToken`, li passa via `document.title`/`postMessage` senza controllo origine; navigazione/popup non limitati | Rimossi WebView2, hook JS, profilo web e acquisizione automatica. Token di utilizzo solo inserito manualmente, verificato fail-closed, cifrato, cancellabile; nessun dato di navigazione |
| M1 | Media | Segreti in un unico blob DPAPI senza entropia, `.bak` e copia in `backup\`, disinstallazione che lascia tutto, errori di salvataggio inghiottiti | DPAPI CurrentUser + entropia applicativa + `CRYPTPROTECT_UI_FORBIDDEN`, file unico in `%LOCALAPPDATA%` senza copie; errori propagati; "Cancella chiavi" e pulizia in disinstallazione; PasswordBox mai precompilate; documentato il limite same-user |
| M2 | Media | `HttpClient` con redirect automatici; header `x-api-key` Anthropic può seguire un redirect; URL updater non vincolati | Handler con `AllowAutoRedirect=false`; endpoint fissi HTTPS; controllo host/schema a ogni hop; header auth solo sull'host previsto; limiti di dimensione, tempo e Content-Type; TLS predefinito senza bypass |
| M3 | Media | .NET 8 EOL (10/11/2026), WebView2, System.Management/WMI, `nvml.dll` risolto per nome | .NET 10 LTS; zero pacchetti NuGet; niente WMI (clock CPU nativo, velocità RAM da SMBIOS); NVML caricato solo da percorsi di sistema assoluti; manifest `asInvoker`; build bloccata/versionata e SBOM |
| B1 | Bassa | Verifica token fail-open | Contratto stretto: HTTP 2xx, JSON valido, `code` numerico 0, `biz_data` presente e non vuoto; nessun salvataggio o messaggio di successo se la verifica non passa |
| B2 | Bassa | Installer non atomico, termina processi per nome, flag distruttivi silenziosi, nessun `asInvoker` | Staging + rename atomico + rollback; hash del payload embedded verificato; termina solo processi con path installato; niente flag silenziosi in release; manifest `asInvoker`; disinstallazione verificata |
| B3 | Bassa | Dump JSON grezzi e log in `%TEMP%`, switch di test in release | Nessun dump grezzo; diagnostica solo su stdout redatto; self-test offline in directory temporanea isolata; nessuna scrittura in `%TEMP%` con nome fisso |
| B4 | Bassa | Mutex/evento prevedibili, `HealStartupPath` riscrive il registro verso qualunque copia | Nomi derivati da SID utente + directory dati; nessun dato sensibile via evento; rimossa la correzione automatica dell'autostart; l'autostart si scrive solo su azione esplicita dell'utente |

Ulteriori regole: validazione rigida di ID e percorsi (allowlist, contenimento nella data dir),
lettura JSON con limite di dimensione e profondità, nessuna deserializzazione polimorfica,
salvataggi atomici con file temporaneo casuale, errori espliciti, nessun segreto in log o
messaggi, DPAPI documentato come protezione contro altri utenti/offline e non contro malware
dello stesso utente.

## 3. Architettura target

```
HWWidget.Next.sln
src/HWWidget.Core/            libreria applicativa (WPF, nessun NuGet di terze parti)
  AppPaths.cs                 percorsi per-utente, data dir iniettabile (--data-dir)
  Models/                     config, metriche, AI, modelli immutabili
  Infrastructure/             file atomici, JSON limitato, DPAPI/SecretStore
  Security/                   policy HTTP, manifest e verifica aggiornamenti
  Services/
    Sensors/                  sampler nativi + SensorService su thread dedicato
    Localization/             catalogo 14 lingue da risorsa embedded
    AiService.cs              DeepSeek/OpenAI/Anthropic + log CLI, budget coerenti
    StartupService.cs         autostart HKCU esplicito
  Ui/
    Theme.cs, Fx.cs           palette, brush congelati, helper
    Sparkline.cs              ring buffer con timestamp, 4 stili reali, render cache
    WidgetView.cs             5 layout, dettagli, AI, DeepSeek, aggiornamento in place
    WidgetWindow.xaml(.cs)    finestra widget, drag/resize, DPI, materiali, menu
    ControlHub.cs, HubTheme.cs hub e template Fluent
    AppController.cs, TrayIcon.cs, Backdrop.cs, AppIcon.cs
src/HWWidgetNext/             eseguibile WinExe + manifest + icona + CLI
src/HWWidgetNext.Setup/       installer WPF per-utente
tests/HWWidgetNext.Tests/     runner console: unit, sicurezza, parser, UI smoke, performance
tools/HWWidgetNext.Release/   generazione chiavi, manifest firmato, pacchetto release
docs/                         piano, architettura, sicurezza, verifica, riferimento grafico
```

### 3.1 Scelte tecniche

- **WPF su .NET 10 LTS** (`net10.0-windows`): mantiene al meglio l'estetica e le API Win32
  già usate; SDK 10.0.405 installato in `C:\Users\Paolo\.dotnet10` per la build.
- **Zero dipendenze NuGet di terze parti**: WPF, WinForms (solo `NotifyIcon`), BCL.
  Rimossi WebView2 e System.Management.
- **Sampler su thread dedicato** con `PeriodicTimer`/cronometro; snapshot immutabile
  pubblicato; UI solo dispatch e binding. Dettagli pesanti (core, engine GPU, volumi)
  campionati su richiesta quando un popup è aperto.
- **Niente WMI**: CPU name/clock da registro + `CallNtPowerInformation`; velocità RAM da
  tabella SMBIOS (`GetSystemFirmwareTable`); PDH per disco/core/engine GPU; NVML via
  `NativeLibrary` da path assoluto; `GetIfTable2` per rete.
- **Vista persistente**: `WidgetView` costruita una volta per configurazione strutturale e
  aggiornata in place (testo/valori/grafici), con cache di pennelli e gradienti congelati.
  Ricalcolo del fit solo su resize/cambio struttura, con debounce; niente 7 ricostruzioni.
- **Configurazione schema 2** in `%LOCALAPPDATA%\HWWidgetNext\widgets`: validazione totale
  (stringhe, finite, range, allowlist), scrittura atomica, niente `.bak` obbligatorio.
- **Segreti separati** dai widget, DPAPI + entropia, nessuna copia; PasswordBox sempre vuote.
- **Test deterministici offline** con directory temporanea e handler HTTP finto; test UI e
  screenshot in ambiente isolato; nessun accesso a rete/registro/chiavi reali.

## 4. Piano di sicurezza operativo

1. **P0 — Rimozione raccolta sessione**: eliminare `DeepSeekLogin`, WebView2, profilo
   `webview`, hook su fetch/XHR e lettura automatica `localStorage`. Il campo "Token di
   utilizzo DeepSeek" resta manuale, con avviso esplicito che è una credenziale di sessione.
   I due endpoint interni sono fissi; nessun redirect; nessun log del token o del corpo.
2. **P0 — Aggiornamenti**: canale firmato ECDSA P-256. Il manifest contiene versione,
   asset, dimensione, SHA-256, URL; la firma copre il manifest canonico. La build incorpora
   la chiave pubblica e l'URL del feed solo se forniti esplicitamente. Nessuna configurazione
   = aggiornamenti disabilitati, nessuna richiesta di rete all'avvio. Download e verifica
   su file esclusivo, poi esecuzione diretta; anti-downgrade; nessun redirect; allowlist
   host; limite dimensione. Strumento di release incluso; test con chiavi effimere.
3. **P1 — Segreti**: SecretStore DPAPI con entropia e `CRYPTPROTECT_UI_FORBIDDEN`; scrive un
   solo file con ACL utente, `WriteThrough`; zero copie `.bak`/`backup`; `Clear()` cancella
   in modo sicuro; uninstaller elimina i segreti; hub mostra solo stato "salvata", permette
   sostituzione e cancellazione.
4. **P1 — Rete**: `NetworkPolicy` costruisce handler senza redirect, timeout, decompressione
   limitata, `MaxResponseBytes`, host HTTPS espliciti; verifica JSON fail-closed; nessun
   header di autenticazione su host inatteso; DeepSeek token validato con entrambi gli
   endpoint; API key DeepSeek ≠ token di sessione.
5. **P1 — Runtime e native**: .NET 10 LTS, manifest `asInvoker` + `PerMonitorV2`; input
   Win32 validato; `NativeLibrary` NVML solo in `%SystemRoot%\System32`; nessun `unsafe`;
   pacchetti lock/SBOM generati; `dotnet list package --vulnerable` e audit statico.
6. **P2 — Installer/IPC/diagnostica**: staging + replace atomico + rollback; hash payload;
   solo processi con path target; mutex/evento con hash SID+data dir; rimozione
   `HealStartupPath`; flag di test assenti in release; report diagnostico redatto.

## 5. Piano di ottimizzazione

| Intervento | Guadagno atteso |
|---|---|
| Campionamento fuori dal thread UI, un solo timer condiviso | UI fluida anche a 0,5 s; nessun blocco WMI/PDH |
| Niente WMI; clock CPU con API nativa; RAM speed da SMBIOS | avvio più rapido, meno CPU, meno superficie COM |
| Dettagli su richiesta (core/engine/volumi) | meno lavoro per tick quando i popup sono chiusi |
| Sampling solo per elementi visibili; pausa a widget nascosti | costo proporzionale a ciò che si vede |
| Snapshot immutabili e strutture riusate | meno allocazioni e GC; thread safety |
| `WidgetView` persistente e aggiornamento in place | niente ricostruzione albero a ogni campione/slider |
| Cache brush/penne/gradienti congelati; decimazione punti | rendering grafici più leggero |
| Fit misurazioni ridotte; resize con debounce | meno layout pass |
| AI solo con widget/provider attivi e chiavi presenti; richieste parallele | rete più rapida, nessun lavoro inutile |
| Cache log CLI con limiti, potatura e scansione mirata | I/O ridotto |
| Chiusura ordinata di PDH/NVML/HWND/timer | nessun handle o risorsa orfana |

Metriche di riferimento da misurare su questa macchina: CPU media e memoria del processo
vecchio vs nuovo a 1 s con lo stesso widget `panelgraph`; tempo di costruzione/aggiornamento
vista; latenza avvio; tempo di campionamento. I numeri saranno riportati in
`docs/VERIFICA.md` senza stime non misurate.

## 6. Piano di ripristino funzionale e grafico

1. **Fondamenta**: soluzione, AppPaths, modelli, `WidgetConfig` schema 2, palette, temi,
   localizzazione, helper WPF, brush congelati.
2. **Widget**: `Sparkline` (area/linea/barre/scalini veri, gradiente, dissolvenza,
   auto-scala, etichette); `WidgetView` con i 5 layout, dettagli popup, AI, DeepSeek,
   valori formattati; test di fit e snapshot PNG.
3. **Shell**: `WidgetWindow` con drag/resize, DPI, posizione per monitor, materiali,
   topmost/desktop/lock/HUD, menu contestuale completo, tray, hotkey, istanza singola,
   autostart, preset corretti.
4. **Hub**: stessa struttura visiva (980×720, sidebar 226, card, switch, slider, combo,
   color picker, expander, focus); tutte le opzioni; nuove card sicurezza (chiavi mai
   mostrate, canale aggiornamenti, cartella dati, cancellazione segreti).
5. **AI/DeepSeek**: saldo ufficiale, costi OpenAI/Anthropic, budget, log Codex/Claude,
   token sessione manuale, modelli/cache/costi/giorni, refresh manuale e periodico,
   fail-closed, valuta coerente, grafico 7 giorni.
6. **Installer/update**: installer WPF per-utente coerente col tema; payload verificato;
   scorciatoie, autostart, uninstall; tool release e verifica manifest firmato.
7. **Test e verifica**: test unitari/offline, test UI smoke, avvio reale in data dir
   temporanea, screenshot con CUA dell'Hub e del widget (confronto con riferimento),
   performance, audit sicurezza, build Release e installer.
8. **Documentazione e consegna**: README, ARCHITETTURA, SICUREZZA, VERIFICA, CHANGELOG,
   note di fork e limiti dichiarati; commit sul ramo fork; artefatti in `artifacts/`.

## 7. Criteri di accettazione (Definition of Done)

- [x] Build Release pulita con .NET 10 LTS, zero warning bloccanti, zero pacchetti NuGet.
- [x] L'app parte, crea/ripristina widget, tutti i 5 layout e i 4 stili di grafico funzionano.
- [x] Sensori reali coerenti (CPU, RAM, disco, rete, GPU quando presente), dettagli popup ok.
- [x] Hub completo e navigabile; modifiche live persistite; lingua e tema funzionanti.
- [x] DeepSeek e AI funzionano con dati reali o fixture; nessuna cattura automatica di token.
- [x] Aggiornamenti: canale assente ⇒ spento; manifest valido ⇒ accettato; firma/hash/host/
      downgrade errati ⇒ rifiutati; nessun redirect segue header di autenticazione.
- [x] SecretStore: round-trip DPAPI, cifratura a riposo, tamper rifiutato, clear effettivo,
      nessun `.bak` o copia in chiaro.
- [x] Self-test offline e test automatici verdi; nessun file residuo in `%TEMP%` o registro.
- [x] Verifica visiva con screenshot del fork e confronto con la versione desktop.
- [x] Misure prestazionali registrate; nessuna regressione evidente.
- [x] README, architettura, sicurezza, verifica e changelog completi.
- [x] Installer compilato e provato in directory di test; artefatti e commit finali consegnati.

## 8. Rischi e mitigazioni

| Rischio | Mitigazione |
|---|---|
| Regressione grafica rispetto alla versione amata | Riferimenti in `docs/reference`, costanti esatte, screenshot del fork, confronto visivo |
| SDK .NET 10 assente altrove | SDK installato in cartella locale; build riproducibile con `dotnet-install`; installer self-contained include il runtime |
| SMBIOS/NVML diversi su altri PC | fallback `n/d` e test di non-regressione; sampler isolati |
| Rimozione cattura automatica token = funzione in meno | mantenuto inserimento manuale con verifica; documentato come scelta di sicurezza |
| Aggiornamento automatico spento senza feed firmato | strumento di release e istruzioni per abilitarlo; nessuna insicurezza silenziosa |
| Test UI instabili per DPI/schermo | test in data dir isolata, misure con tolleranze, screenshot CUA |
| Tempo/ampiezza della riscrittura | moduli disaccoppiati, deleghe parallele, integrazione e test continui; nessun taglio silenzioso |

## 9. Stato di avanzamento

Aggiornato durante l'esecuzione; il dettaglio delle verifiche è in `docs/VERIFICA.md`.

| Fase | Stato |
|---|---|
| 0. Analisi, audit, piano, fork | completata |
| 1. Fondamenta e sicurezza di base | completata |
| 2. Sensori | completata (132 check; 1,25 ms/tick senza dettagli) |
| 3. Widget e grafici | completata (5 layout, 4 stili, 168 check, PNG) |
| 4. Shell, tray, hub | completata (380 check Hub; verifica CUA reale) |
| 5. AI e DeepSeek | completata (1.852 check; token manuale fail-closed) |
| 6. Installer e aggiornamenti | completata (130 check update; installazione reale testata) |
| 7. Test, UI reale, prestazioni | completata (2.771 check; −17,5% CPU, −8,2% WS; avvio 1,1–1,3 s) |
| 8. Documentazione, artefatti, commit | completata |

Esito: **2.771 verifiche superate, 0 fallite**; build Release 0 errori/0 avvisi; artefatti
e hash in [VERIFICA.md](VERIFICA.md). Il piano è stato seguito integralmente; le uniche
deviazioni deliberate sono documentate in [SICUREZZA.md](SICUREZZA.md) (rimozione raccolta
automatica token, aggiornamenti spenti senza feed firmato, dati separati dalla v1.2.4).
