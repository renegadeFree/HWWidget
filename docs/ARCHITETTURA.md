# Architettura di HW Widget Next

## 1. Vista d'insieme

HW Widget Next è una riscrittura da zero di HW Widget in C#/WPF su .NET 10 LTS.
Un solo processo ospita più finestre widget, un'icona di notifica, l'Hub di controllo e
un sampler condiviso. Non ci sono pacchetti NuGet di terze parti: WPF, WinForms (solo
`NotifyIcon`), BCL e P/Invoke mirati.

```
┌──────────────────────────── HWWidgetNext.exe (WinExe) ────────────────────────────┐
│ Program: CLI, istanza singola, DispatcherUnhandledException, avvio               │
└───────────────────────────────────┬───────────────────────────────────────────────┘
                                    │
┌──────────────────────────── HWWidget.Core ───────────────────────────────────────┐
│ AppController                                                                     │
│   ├─ WidgetWindow × N ── WidgetView + WidgetSeriesStore + Sparkline              │
│   ├─ TrayIcon, hotkey Ctrl+Alt+H, menu contestuale                               │
│   ├─ ControlHub (HubTheme, controlli Fluent)                                     │
│   ├─ SensorService (thread sampler) ── Cpu/GPU/RAM/Disk/Network + dettagli       │
│   ├─ AiService ── DeepSeek / OpenAI / Anthropic / log CLI                        │
│   ├─ UpdateService ── UpdateVerifier (ECDSA P-256) + download verificato         │
│   ├─ SettingsStore / PreferencesStore / SecretStore (DPAPI)                      │
│   ├─ Loc (14 lingue), Palette/Tema, Backdrop, Formats                            │
│   └─ LegacyConfigImporter, OfflineSelfTest                                        │
└───────────────────────────────────────────────────────────────────────────────────┘
```

Progetti:

| Progetto | Ruolo |
|---|---|
| `src/HWWidget.Core` | libreria applicativa: modelli, infrastruttura, sicurezza, servizi, UI |
| `src/HWWidgetNext` | eseguibile WinExe, manifest, icona, CLI |
| `src/HWWidgetNext.Setup` | installer WPF per-utente con payload incorporato e verifica hash |
| `tests/HWWidgetNext.Tests` | runner console autonomo, test offline e smoke test |
| `tools/HWWidgetNext.Release` | generazione chiavi P-256, firma e verifica manifest update |

## 2. Avvio e ciclo di vita

1. `Program.Main` gestisce `--version`, `--help`, `--selftest` (offline), `--import-legacy`
   e `--data-dir`.
2. Crea mutex/evento `Local\HWWidgetNext.<hash(SID+dataDir)>.…`; se l'istanza esiste già
   segnala l'evento `ShowHub` e termina.
3. Crea `Application` (`OnExplicitShutdown`), `AppController`, quindi `Start()`.
4. `Start`: inizializza lingua, render mode, avvia `SensorService`, apre i widget non
   chiusi (o `main` se nessuno), crea tray, registra hotkey, avvia timer AI e controllo
   aggiornamenti solo se il canale firmato è configurato.
5. `ExitAll`: salva posizioni, chiude Hub e widget, ferma servizi, rimuove tray/hotkey e
   termina il dispatcher.

`AppController` è l'unico punto di composizione; le finestre non creano servizi propri.

## 3. Modello dati e persistenza

- `AppPaths`: `%LOCALAPPDATA%\HWWidgetNext` di default, override `--data-dir` (usato dai
  test). Chiave istanza = SHA-256(SID utente + path data dir) troncato.
- `WidgetConfig` (schema 2): un file per widget in `widgets\settings.json` /
  `settings-<id>.json`. Enum tipizzati (`WidgetLayout`, `GraphStyle`, `AppTheme`,
  `BackdropKind`); liste allowlist per elementi, provider, colori; clamp e finitezza in
  `Sanitized()`. `Clone()` via serializzazione.
- `SettingsStore`: lettura con limite 256 KB; fallback al `.bak` solo per le impostazioni;
  scrittura atomica `.tmp` casuale → `File.Replace`; `UsedIds/OpenIds/ClosedIds/NewId`;
  `Delete` rimuove anche il backup. ID validati e percorsi confinati.
- `PreferencesStore`: `preferences.json` (refresh AI 5/15/60/180 minuti, controllo
  aggiornamenti all'avvio).
- `SecretStore`: `secrets.dat` = magic `HWN1` + blob DPAPI; nessun backup; vedi
  [SICUREZZA.md](SICUREZZA.md).
- `Loc`: `language.txt`.
- `LegacyConfigImporter`: conversione esplicita dei soli JSON widget della vecchia
  installazione; nessun segreto.

## 4. Sensori

`SensorService` possiede un thread dedicato e un `AutoResetEvent`/attesa a intervallo;
pubblica `SensorSnapshot` immutabili (`record` con liste readonly). Nessun sampler tocca
il dispatcher WPF: la UI riceve gli snapshot sul thread UI tramite `AppController`.

| Sensore | Fonte | Dettagli |
|---|---|---|
| CPU load | `GetSystemTimes` (delta idle/kernel/user) | — |
| CPU clock/nome | Registro (`ProcessorNameString`, `~MHz`) + `CallNtPowerInformation(ProcessorInformation)`; niente WMI | — |
| Core CPU | PDH `\Processor Information(*)\% Processor Time` (fallback `Processor(*)`) | solo se `DetailKind.CpuCores` |
| RAM | `GlobalMemoryStatusEx`; velocità da tabella SMBIOS (`GetSystemFirmwareTable('RSMB')`, tipo 17) | — |
| Disco | PDH `\PhysicalDisk(_Total)\Disk Read/Write Bytes/sec` | volumi `DriveInfo` solo se `DetailKind.Volumes` |
| Rete | `GetIfTable2` a offset fissi; selezione NIC fisica/sticky; `GetIfTable2` è una syscall | elenco interfacce solo se `DetailKind.Network` |
| GPU | NVML via `NativeLibrary` da path assoluto di sistema; degrade graceful | engine via PDH `\GPU Engine(*)\Utilization Percentage` solo se `DetailKind.GpuEngines` |

Ottimizzazioni: WMI eliminato; dettagli costosi su richiesta; il thread dorme se nessun
widget visibile; un solo sampler per N widget; niente copie di struct native grandi;
handle PDH/NVML chiusi in `Dispose`.

## 5. UI widget

- `Sparkline` (FrameworkElement): disegno diretto con `DrawingContext`, stili Area,
  Linea, Barre, Scalini reali; gradiente area, dissolvenza laterale, baseline, auto-scala;
  pennelli/gradienti congelati e cache; nessuna allocazione di geometrie a ogni frame
  oltre il necessario.
- `SeriesBuffer`/`WidgetSeriesStore`: ring buffer con timestamp UTC, capacità 1200;
  finestra visibile in secondi; condiviso fra rebuild della vista.
- `WidgetView`: costruita una volta per configurazione strutturale; `Bind(snapshot, push)`
  aggiorna testi, barre, grafici e popup in place. Cinque layout:
  - `rows`: righe compatte con grafico a destra;
  - `cards`: card per elemento, valore grande a sinistra, grafico, secondarie;
  - `tiles`: griglia 1/2 colonne con icona, valore, barra, sparkline;
  - `panel`: pannello a sezioni con barre e soglie verde/ambra/rosso;
  - `panelgraph`: come panel, con grafici estesi fino ai bordi card.
- Dettagli (CPU core, GPU engine, RAM, volumi, rete) in `Popup` aggiornato live; icona
  accessibile; evento `DetailDemandChanged` → `SensorService.SetDetails`.
- Blocchi AI e DeepSeek: vedi §6.
- `WidgetWindow`: chrome personalizzato, raggio 12, root padding 12/10, drag e resize
  manuale (7 px), DPI per-monitor, posizione in pixel fisici per monitor, owner desktop
  per Win+D, `WS_EX_NOACTIVATE|TOOLWINDOW`, HUD click-through, materiali DWM.
- Fit: misura il contenuto naturale; se non entra riduce progressivamente la scala
  (fino a 0,2); se avanza spazio lo assegna ai grafici tramite stima lineare su due
  misure. Cresce solo quando una modifica dell'utente lo richiede.
- Menu contestuale completo (contenuto, preset, layout, grafici, aspetto, colori,
  posizione, aggiornamento, sistema) con stile `MenuStyles` in cache per tema.

## 6. AI e DeepSeek

- `AiService` orchestra `DeepSeekService` + client OpenAI/Anthropic + scanner log locali.
- DeepSeek: saldo ufficiale con API key; uso/costi da API interne con token manuale;
  parsing fail-closed in `DeepSeekService`; `DeepSeekVerification` usato dall'Hub.
- OpenAI/Anthropic: costi del mese di calendario UTC e ultimi 7 giorni; paginazione
  limitata; importi aggregati.
- Log CLI: `LocalCliTokenScanner` limita file, dimensione, età, symlink; cache e prune.
- `AiSnapshot` viene pubblicato in `SensorService.UpdateAi`, così tutti i widget
  condividono lo stesso risultato; refresh periodico o manuale single-flight.
- Budget: `WidgetConfig.AiBudgets` (USD); il widget calcola rimasto/consumato per
  provider; DeepSeek usa il saldo per "rimasto" e lo speso storico per "consumato".
- Il refresh manuale dal widget alza `RefreshRequested`; nessuna chiamata statica dalla
  vista.

## 7. Hub di controllo

- `HubTheme`: dizionario di stile WPF (card, bottoni, switch, slider, combo, textbox,
  scrollbar, focus). `ControlHub`: shell 980×720, title bar 44, sidebar 226, contenuto
  scrollabile.
- Pagine: Aggiungi widget (8 preset), pagina per widget (azioni, composizione, elementi,
  AI, ordine, dimensioni, grafici, colori, comportamento), Impostazioni app (lingua,
  chiavi/verifica, aggiornamenti, avvio/HUD, manutenzione, widget chiusi, informazioni).
- Le modifiche mutano `WidgetConfig` e chiamano `ApplyConfig()`/`SetWindowSize()`; il
  widget si aggiorna live. La navigazione si aggiorna via `WidgetsChanged` (niente
  polling).
- Le PasswordBox non vengono mai precompilate; lo stato mostra solo presenza. L'Hub
  orchestra verifica/salvataggio/cancellazione dei segreti.

## 8. Aggiornamenti e installer

- `UpdateManifest`/`UpdateVerifier`: formato, canonicalizzazione, firma e regole in
  `Security/`; `UpdateService`: feed, download, verifica e avvio diretto.
- `UpdateBuildOptions.FromAssembly` legge i metadata di build; senza feed+chiave il
  servizio è spento.
- `UpdateWindow`: conferma, progresso, annullamento, stato; l'installer riceve
  `--update --wait-pid <pid>`.
- `Setup`: verifica hash payload incorporato, installazione atomica per-utente,
  scorciatoie IShellLink, registro HKCU, disinstallazione con conferma e pulizia segreti.

## 9. Test e diagnostica

- `tests/HWWidgetNext.Tests`: runner a riflessione su classi statiche `*Tests.Run()`.
  `TestHarness.Check` conta pass/fail; nessun framework esterno.
- Gruppi: `CoreTests`, `SecretTests` (in CoreTests), `Network`, `Localization`,
  `LegacyImport`, `AiTests`, `SensorTests`, `WidgetTests`, `HubTests`, `UpdateTests`,
  `SelfTestRunner`; test UI reali/screenshot in `UiSmokeTests`/script di verifica.
- `HWWidgetNext.exe --selftest`: controlli offline incorporati (config, DPAPI, locale,
  preset, formattazioni) in directory temporanea casuale rimossa.
- `docs/VERIFICA.md` registra comandi, risultati, screenshot e misure; i PNG di
  riferimento sono in `docs/reference/`.

## 10. Scelte e compromessi

- **WPF invece di WinUI/Avalonia**: mantiene fedelmente l'estetica e le API Win32 già
  collaudate, senza dipendenze esterne.
- **Niente WebView2**: si perde il pulsante "acquisisci token automaticamente"; si
  guadagna eliminazione di un browser embedded persistente e di hook JS su credenziali.
- **Niente WMI**: nome/clock CPU e velocità RAM richiedono API native/SMBIOS; fallback
  `n/d` su hardware che non espone i dati.
- **Aggiornamenti spenti di default**: nessuna auto-installazione non verificabile; il
  canale firmato è pronto e testato, va solo configurato in build e pubblicato.
- **Dati separati**: nessuna collisione con la versione classica e nessuna migrazione
  implicita di credenziali; import esplicito dei soli widget.
