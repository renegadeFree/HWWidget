# Verifica — HW Widget Next

Ambiente: Windows 11 (build 26300), AMD64, 24 processori logici, 64 GB RAM,
NVIDIA GeForce RTX 3080 Ti 12 GB, due monitor (DISPLAY1 3440×1440 principale,
DISPLAY2 1920×1080). Data prove: 24 dicembre 2026. SDK: .NET 10.0.405
(installato in `C:\Users\Paolo\.dotnet10`), runtime 10.0.16.

Tutti i test offline usano directory temporanee casuali eliminate al termine; non usano
chiavi reali, non chiamano la rete e non modificano il registro. L'app classica
dell'utente non è stata modificata; il fork è stato eseguito in una data dir di test
separata e poi chiuso.

## 1. Baseline: HWWidget 1.2.4 installata

Stato misurato con l'app classica in esecuzione, i due widget aperti dall'utente
(`settings.json`, `settings-w4.json`) e l'Hub aperto. Campione di 30 s, processo 25488:

| Metrica | Valore |
|---|---|
| CPU media | 1,77% di un core (0,074% dei 24 core) |
| Working set | 392,2 MB (da 396,2) |
| Memoria privata | 247,7 MB (da 251,6) |
| Handle | 941 |
| Thread | 27 |
| Firma Authenticode | `NotSigned` |
| Avvio a freddo | non misurato (processo già attivo) |

La versione classica usa WMI, ha WebView2 tra le dipendenze e campiona tutto sul thread
UI; il valore CPU include l'Hub aperto e due widget.

## 2. Build finale

Comando: `.\build.ps1 -Target all -Configuration Release` (build soluzione, test offline,
publish self-contained, installer).

| Voce | Risultato |
|---|---|
| Build soluzione Release | **0 errori, 0 avvisi** |
| Dipendenze NuGet dichiarate | **0** (`PackageReference` assenti) |
| Dipendenze automatiche SDK | solo `Microsoft.NET.ILLink.Tasks` 10.0.16 per il single-file |
| `dotnet list package --vulnerable --include-transitive` | nessun pacchetto vulnerabile in tutti i 5 progetti |
| Runtime | .NET 10.0.16 LTS (non più .NET 8 EOL) |

Artefatti finali (in `artifacts/`, gitignored):

| File | Dimensione | SHA-256 |
|---|---|---|
| `HWWidgetNext.exe` (portable self-contained single-file) | 69.603.073 byte | `db49e7be0ed1d4d028484ec359b22b1d43e30e0cb251f0266e6e2f778a865ec8` |
| `HWWidgetNextSetup.exe` (installer self-contained, payload incluso) | 131.135.404 byte | `631abe668e3b34da787795d3bd53f58305d59118d1fa5157a664c1c216eb2c2e` |

`Get-FileHash artifacts\HWWidgetNext.exe` coincide con
`dist-next\HWWidgetNext.exe.sha256` e con l'hash incorporato nell'installer.
`artifacts\HWWidgetNextSetup.exe --verify` → `Payload HW Widget Next 2.0.0 · 69603073
byte · SHA-256 db49e7… · OK`, exit 0.

`Get-AuthenticodeSignature` su entrambi gli artefatti: `NotSigned` — previsto e
dichiarato; la fiducia degli aggiornamenti è nel manifest P-256 (vedi §6).

## 3. Test automatici

Comando: `.\build.ps1 -Target test -Configuration Release` (equivalentemente
`dotnet run --project tests\HWWidgetNext.Tests -c Release --no-build`).

**Risultato finale: 2.771 verifiche superate, 0 fallite, 0 gruppi con errori** (7 gruppi):

| Gruppo | Verifiche | Copertura |
|---|---:|---|
| `AiTests` | 1.852 | DeepSeek saldo/uso/costi e fail-closed, valute, giorni, OpenAI/Anthropic mese UTC/settimana/paginazione, header auth, redirect non seguiti, limiti 4 MB, timeout/cancellazione, nessun segreto in Status/errori, scanner log Codex/Claude con cache/limiti/reparse point, `TimeProvider` deterministico |
| `CoreTests` | 106 | config (NaN/Infinity, enum, colori, provider, budget, ordine), preset, path traversal, store atomico/backup/oversize, DPAPI e SecretStore (plaintext assente, tamper, rotazione, clear, CRLF), NetworkPolicy (schema/host/porta/userinfo/redirect/limiti), locale 14 lingue e collisione Uso/Consumo, formattazioni, import legacy senza segreti |
| `HubTests` | 380 | tema, costruzione reale Hub su data dir temporanea, tutte le pagine, switch/slider/colori/budget/ordine, aggiornamenti live senza rebuild, sanitize e riallineamento switch, HUD, monitor, chiusura→widget chiusi, lingua, unsubscribe |
| `SelfTestRunner` | 3 | `OfflineSelfTest` exit 0, nessun FAIL, nessun segreto stampato |
| `SensorTests` | 132 | sensori reali in range, SMBIOS 6000 MT/s, CPU/GPU/PDH/rete, dettagli on-demand, 5 snapshot in ~2,05 s, `UpdateAi` sul thread sampler, stop/dispose |
| `UpdateTests` | 130 | manifest valido, manomissione di ogni campo, firma di altra chiave, downgrade/uguale, host/URL/feed non validi, JSON malformato/duplicato/oversize, download hash/size/overflow/cleanup, redirect GitHub ammessi e cross-host rifiutati, `LaunchInstaller`, canale non configurato senza rete |
| `WidgetTests` | 168 | 5 layout a 220/340/520 px, 4 stili (Step≠Line, Area≠Line), auto-scala Rete/Disco, barre/1 campione, ring buffer 1200 e finestra temporale, `Bind(false)` senza doppioni, AI/DeepSeek/budget, popup e nomi accessibili, PNG di verifica |

Self-test incorporato: `artifacts\HWWidgetNext.exe --selftest` → **21 superati, 0 falliti**,
exit 0 (config, preset, DPAPI round-trip, locale, tema, formattazioni, in directory
temporanea casuale rimossa).

Prove del tool di release (`tools\HWWidgetNext.Release`): `keygen` su chiave effimera,
`sign` su `HWWidgetNextSetup.exe` (v2.0.1), `verify --current-version 2.0.0` → valido
(exit 0), `verify --current-version 2.0.1` → rifiutato (exit 1, anti-downgrade);
chiavi private di prova eliminate subito dopo. I test `UpdateTests` coprono anche
tamper, hash errato, redirect, limiti e path.

## 4. Sensori e prestazioni

### 4.1 Valori reali (run finale)

- CPU: AMD Ryzen 9 7900X3D 12-Core Processor, 4401 MHz correnti (max registro 4392; il
  boost può superare il nominale), uso 7,2% al primo campione.
- RAM: 30,7/63,1 GB (48,7%), **6000 MT/s** da SMBIOS (verificato una tantum contro
  `Win32_PhysicalMemory` della vecchia app: 6000/6000).
- Rete: Wi-Fi (TP-Link Wi-Fi 7 PCIe Adapter), link 2,9 Gbps, 5 interfacce; il filtro
  NDIS “Wi-Fi-Native WiFi Filter Driver” è ora escluso (nella v1.2.4 vinceva la scelta
  dell'adattatore).
- Disco: PDH lettura/scrittura ≥ 0; 7 volumi fissi.
- GPU: RTX 3080 Ti, device 1; uso 21%, VRAM 3,1/12,0 GB, 57 °C, 88/370 W, 720 MHz;
  17 engine GPU (`3D`, `Compute 0/1`, `Copy`, `Video Decode`, …); 24 core CPU.
- Tick sampler: **1,25 ms** senza dettagli; **6,04 ms** con tutti i dettagli (core,
  engine, volumi, interfacce) nella run finale. Range osservato nei test: 1,25–2,3 ms
  senza dettagli, 5,4–6,9 ms con dettagli.

### 4.2 Confronto a regime: stesso stato percepito (2 widget + Hub aperto)

Campione di 30 s per processo, contatori `TotalProcessorTime`/`WorkingSet64`/
`PrivateMemorySize64`/`HandleCount`.

| Metrica | HWWidget 1.2.4 | HW Widget Next 2.0.0 | Variazione |
|---|---:|---:|---:|
| CPU (% di un core) | 1,77% | 1,46% | **−17,5%** |
| CPU (% dei 24 core) | 0,074% | 0,061% | −17,6% |
| Working set | 392,2 MB | 360,2 MB | **−8,2%** |
| Memoria privata | 247,7 MB | 224,0 MB | **−9,6%** |
| Handle | 941 | 830 | **−11,8%** |
| Thread | 27 | 24 | −11,1% |

Caveat di misura: la baseline classica era in esecuzione da ore, con l'Hub sulla pagina
widget e i due widget dell'utente; il fork è stato avviato da poco con gli stessi due
widget importati (stesse dimensioni/layout/colori) e Hub aperto sulla pagina iniziale.
La riduzione di memoria è modesta perché WPF + DWM + Hub dominano il working set; la
riduzione CPU deriva da sampler fuori dal thread UI, niente WMI e dettagli on-demand.
Il fork non usa WebView2.

### 4.3 Altri numeri

- Avvio a freddo (portable single-file → Hub visibile, 3 run): **1.318 / 1.132 / 1.139 ms**.
- `WidgetTests`/harness Release: `Bind` in place ~0,018 ms e ~1,37 KB per aggiornamento
  (599 bind, panelgraph@340, senza rendering); costruzione + measure ~27 ms/vista.
- Grafici: 1.200 campioni, 4 stili, auto-scala; nessun ridisegno dell'albero a ogni tick.

## 5. Verifica visiva

Prove reali sul fork avviato con dati importati dalla configurazione desktop, Hub aperto
e due widget visibili. Per evitare sovrapposizione con i widget dell'app classica
(ancora in esecuzione su DISPLAY2) durante la cattura i widget di test sono stati spostati
su DISPLAY1 in primo piano; la configurazione importata è rimasta quella dell'utente.

Screenshot del fork (in `docs/screenshots/`):

- [hub-add.png](screenshots/hub-add.png) — Hub reale, pagina Aggiungi widget (CUA).
- [hub-widget.png](screenshots/hub-widget.png) — Hub reale, pagina widget “TUTTO” (CUA).
- [hub-app.png](screenshots/hub-app.png) — Hub reale, Impostazioni app con spiegazioni
  sicurezza e token manuale (CUA).
- [hub-keys.png](screenshots/hub-keys.png) — sezione Chiavi: PasswordBox vuote,
  “Non salvata”, percorso `secrets.dat`, avviso DPAPI, espressione console completa.
- [hub-widget-elements.png](screenshots/hub-widget-elements.png),
  [hub-widget-ai.png](screenshots/hub-widget-ai.png),
  [hub-widget-switches.png](screenshots/hub-widget-switches.png) — sezioni espandibili
  reali con blur DWM.
- [live-widget-main.png](screenshots/live-widget-main.png) — widget principale reale
  (326×1003): CPU/GPU/RAM/Disco/Rete, dati live, colori personalizzati, grafici.
- [live-widget-ds.png](screenshots/live-widget-ds.png) — widget DeepSeek reale 324×481
  senza credenziali: saldo `n/d`, Oggi/Mese `n/d`, hint verso Hub.
- `widget-rows.png`, `widget-cards.png`, `widget-tiles.png`, `widget-panel.png`,
  `widget-panelgraph.png`, `widget-panelgraph-light.png` — render WPF dei 5 layout e
  tema chiaro con fixture complete.

Confronto con i riferimenti della versione desktop (`docs/reference/`): l'Hub riproduce
la struttura 980×720, sidebar 226, card e controlli; i widget riproducono palette,
tipografia, spaziature, icone, barre, grafici e card DeepSeek. Scostamenti intenzionali:
icone informative `ⓘ` per i dettagli, testo di sicurezza aggiornato, nessun pulsante di
acquisizione automatica token, refresh DeepSeek come Button accessibile. Nei test il
tema chiaro è stato corretto (testi DeepSeek più scuri, sfondi coerenti).

Nota: la schermata `Ds` con dati reali non è stata possibile senza inserire credenziali
reali (volutamente non usate nei test); il layout DeepSeek pieno è verificato dai PNG
con fixture e dai test `WidgetTests`/`AiTests`. La rete reale delle API non è stata
chiamata con chiavi dell'utente.

## 6. Sicurezza: prove e ispezione

| Controllo | Esito |
|---|---|
| `PackageReference` | 0; nessun WebView2/System.Management/WMI |
| `dotnet list package --vulnerable --include-transitive` | nessun pacchetto vulnerabile |
| Pattern vietati (`WebView2`, `System.Management`, `DllImport("nvml`, `AllowAutoRedirect = true`, `--update-silent`, dump `hwwidget-ds-*`) | solo menzioni in commenti/documentazione; nessun uso funzionale |
| `BEGIN PRIVATE KEY` / token reali nel repo | nessun match |
| DPAPI round-trip, nessun plaintext/.bak, tamper rifiutato, rotazione, clear | `CoreTests`/`SelfTestRunner` verdi |
| Rete: HTTP/host/porta/userinfo/suffisso rifiutati, redirect non seguito, risposta >4 MB rifiutata, Content-Length eccessivo rifiutato | `CoreTests` verdi; `AiTests` verificano redirect/limite/header auth |
| DeepSeek fail-closed: `code` mancante/stringa/non zero, `biz_data` vuoto, token=API key, 401/403, nessun salvataggio su errore | `AiTests` verdi |
| Update: manifest valido, tamper campi, chiave errata, downgrade, host non consentito, redirect cross-host, hash/size errati, cleanup | `UpdateTests` 130 verdi; smoke tool reale |
| Import legacy non copia `keys.dat`, backup, `webview` | `CoreTests.LegacyImportTests` verdi |
| Installer: `--verify` hash payload OK; payload alterato rifiutato; `asInvoker` nel manifest | `--verify` OK; ispezione manifest; test hash/errore in `UpdateTests` |
| `--selftest` offline | 21/21, nessuna rete/registro/chiave reale |
| Authenticode | `NotSigned` (limite dichiarato, non un falso positivo) |

Prova reale installer (UI CUA, build della stessa release):

1. avviato `HWWidgetNextSetup.exe`; deselezionati “Avvia con Windows” e “Crea
   collegamento sul desktop”; cliccato “Installa”; risposto “No” all'avvio immediato;
2. verificato: `%LOCALAPPDATA%\Programs\HWWidgetNext` con `HWWidgetNext.exe` (69.6 MB) e
   copia setup; creato solo il collegamento Start Menu; `HKCU\…\Run\HWWidgetNext` assente;
   collegamento desktop assente; voce `Uninstall\HWWidgetNext` con versione 2.0.0,
   `UninstallString` e `InstallLocation` corretti; installazione classica
   (`C:\Users\Paolo\AppData\Local\Programs\HWWidget\HWWidget.exe`) e relativo valore
   `Run\HWWidget` intatti;
3. cliccato “Disinstalla”, confermato: rimossi collegamento Start Menu, chiave
   Uninstall, eseguibile; il file setup in esecuzione viene rimosso al riavvio (residuo
   noto degli installer Windows); chiusa la finestra e rimossa la directory residua di
   test; verificato che l'app classica e il suo avvio automatico sono ancora presenti.

La build finale aggiunge solo il messaggio esplicito sul file setup differito; il
percorso di installazione/disinstallazione è lo stesso verificato sopra.

## 7. Limiti e cose non verificate

- **API reali con credenziali utente**: non chiamate. DeepSeek/OpenAI/Anthropic sono
  verificati con fixture e handler finto (1.852 check); il saldo/uso reale richiede che
  l'utente inserisca le proprie chiavi nell'Hub. Il token di sessione DeepSeek è una
  credenziale di account e le API interne non sono ufficialmente documentate.
- **Popup dettagli in finestra reale**: verificati da `WidgetTests` e da una probe con
  finestra reale dell'agente UI (eventi CpuCores/GpuEngines/Volumes/Network e
  aggiornamento live); non inclusi negli screenshot CUA del lead.
- **ComboBox/focus ring/tastiera, massimizzazione Hub, apertura browser, cancellazione
  chiavi via MessageBox**: coperti da test logici/UIA dove possibile, non tutti
  fotografati in UI reale.
- **Installer**: test reale distruttivo eseguito in ambiente utente e ripulito; non è
  stato firmato con certificato Authenticode commerciale.
- **Rete in produzione**: le chiamate reali dipendono da disponibilità/termini delle API
  di terzi; il fork fallisce chiuso mostrando `n/d`. Nessun dato viene inviato ad altri.
- **Localizzazione**: 14 lingue sulle ~140 voci storiche; le nuove voci di sicurezza/Hub
  non hanno traduzioni in tutte le lingue e ricadono sull'italiano (o inglese storico).
- **GPU**: solo NVML (NVIDIA); su AMD/Intel `n/d`. SMBIOS può non esporre la velocità RAM.
- **Misure**: campione unico di 30 s per app, non un benchmark statistico; il cold start
  riguarda il single-file su questa macchina. I numeri sono riproducibili con i comandi
  descritti.
- **Firma update**: canale spento nella build consegnata; abilitarlo richiede feed e
  chiave pubblica in build. La sicurezza dipende dalla custodia della chiave privata.
