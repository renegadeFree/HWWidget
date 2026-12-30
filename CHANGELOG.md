# Changelog — HW Widget Next

## 2.1.0 — 30 dicembre 2026

Riscrittura completa in **Rust + Tauri 2** (`rust/`), pubblicata come `HWWidgetRs.exe`.
Sostituisce l'implementazione .NET 10 della 2.0.0, che resta nel repository
(`src/`, `tests/`, `tools/`) solo come storico.

### Aggiunto

- Applicazione Rust + Tauri 2 con WebView2 locale: sensori CPU/GPU (NVML)/RAM (SMBIOS)/
  disco/rete, modulo AI (DeepSeek, OpenAI/Anthropic, log CLI Codex/Claude, budget),
  segreti `HWR1` + DPAPI, store atomico con backup, tray, hotkey globale, autostart,
  single-instance, selftest offline.
- Nuovo Hub «Banco di misura»: Plancia, editor Widget con palco 1:1, Aggiungi con miniature
  vive, Aspetto, AI & provider, Impostazioni; tema chiaro/scuro, accento, scala, lingua IT/EN,
  layout responsive 1120×760 e 900×620.
- Renderer condiviso unico per finestra widget, palco dell'Hub, miniature e anteprime:
  5 layout, 4 stili grafico (Area/Linea/Barre/Scalini), temi, popup dettagli, menu
  contestuale, 8 colori + hex personalizzati.
- `rust/build.ps1` (`check|test|build|selftest|all`), 48 test unitari Rust, selftest con
  13 controlli, `dist\HWWidgetRs.exe` + `.sha256`.
- Documentazione `docs/REWRITE/` (piano, specifica, design Hub, contratto, architettura,
  sicurezza, verifica) e nuovo `rust/README.md`.

### Correzione e allineamento alla versione classica

- **Angoli e bordo**: chrome DWM (`DWMWA_WINDOW_CORNER_PREFERENCE=ROUND`,
  `DWMWA_BORDER_COLOR=NONE`, tema chiaro/scuro) e Acrylic legacy con tint legato a
  `PanelOpacity` (o Mica/MicaAlt/Acrylic DWM); stile `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`
  come la classica, riapplicato dopo ogni modifica di Tauri. Niente spigoli quadrati dietro
  gli angoli arrotondati e niente bordo accento di Windows sulla finestra attiva.
- **Ridimensionamento**: lo spazio libero viene diviso tra i grafici (`--wv-extra`,
  controparte di `_extraGraph`); se il contenuto non entra, la scala `fit` lo riduce.
  360×500 con 3 righe → 3 grafici da 159 px, contenuto 478 px = spazio disponibile;
  360×80 → scala 0.644 senza overflow.
- **Colori e configurazione**: i colori personalizzati per elemento valgono solo per i
  layout Pannello / Pannello + grafici (come `WidgetView.cs`); Righe, Card e Tessere usano
  la palette del tema. Al primo avvio con profilo nuovo i widget della classica
  (`%APPDATA%\HWWidget`) vengono importati automaticamente (soli widget: colori, layout,
  posizione, scala; niente chiavi/backup/preferenze).
- **Posizioni**: salvate come nella classica (`monitor` + `offsetX/offsetY` relativi all'area
  di lavoro), con ripristino multi-monitor e clamp nell'area visibile.
- **HUD**: stato per widget in `config.clickThrough`; `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`)
  inverte tutti i widget aperti (`ToggleHudAll`), il tray imposta tutti, il menu contestuale
  toggla solo il widget corrente; in HUD i clic passano al desktop.

### Note

- WebView2 Runtime è prerequisito (presente su Windows 11); aggiornamenti automatici spenti
  in questa build; binario non firmato Authenticode.
- Limiti noti: `keepOnDesktop`/Win+D non applicato; widget `NOACTIVATE` → menu contestuale
  col mouse (`Esc`/tastiera non raggiungono la finestra del widget); GPU solo NVIDIA;
  il widget DeepSeek senza token resta con spazio vuoto sotto (come la classica).

## 2.0.0 — 24 dicembre 2026

Riscrittura completa da zero come fork di HW Widget 1.2.4 (ramo `fork/hwwidget-next`).

### Aggiunto

- Architettura modulare `HWWidget.Core` + `HWWidgetNext` + `HWWidgetNext.Setup` + test +
  tool di release; zero dipendenze NuGet di terze parti.
- .NET 10 LTS (SDK 10.0.405 / runtime 10.0.16), manifest `asInvoker`, DPI PerMonitorV2.
- Sensori senza WMI: clock CPU nativo (`CallNtPowerInformation`), velocità RAM da SMBIOS,
  NVML caricato solo da path assoluti di sistema, PDH/`GetIfTable2` read-only.
- `SensorService` su thread dedicato con snapshot immutabili, dettagli (core CPU, engine
  GPU, volumi, interfacce) campionati solo quando un popup è aperto; pausa senza widget
  visibili; `UpdateAi` thread-safe.
- `Sparkline` con stili Area/Linea/Barre/Scalini reali, timestamp, auto-scala, cache di
  brush/gradienti; `WidgetView` persistente aggiornata in place; 5 layout fedeli;
  nuova grafica DeepSeek con grafico 7 giorni e etichette; tema chiaro corretto.
- Hub di controllo riscritto con stile desktop: 980×720, sidebar 226, pagine Aggiungi /
  widget / Impostazioni app, switch/slider/combo/colori/expander accessibili, nessun
  timer di polling, aggiornamenti live senza rebuild della pagina.
- Sicurezza: `SecretStore` DPAPI con entropia e senza backup; `NetworkPolicy` senza
  redirect automatici, host fissi, limiti di risposta; manifest aggiornamenti firmato
  ECDSA P-256, verifica SHA-256/dimensione, allowlist host, anti-downgrade, download in
  directory casuale sotto `%LOCALAPPDATA%`, niente modalità silenziosa; installer
  atomico con verifica hash payload e scorciatoie IShellLink; import legacy dei soli
  widget (`--import-legacy`).
- Test offline deterministici: 2.771 verifiche in 7 gruppi; `--selftest` offline
  incorporato (21 check); PNG di verifica dei layout.
- Strumento `HWWidgetNext.Release` per chiavi, firma e verifica manifest.
- Documentazione: piano, architettura, sicurezza, verifica, changelog, screenshot e
  riferimenti grafici.

### Cambiato

- Dati e istanze in `%LOCALAPPDATA%\HWWidgetNext`, installazione in
  `%LOCALAPPDATA%\Programs\HWWidgetNext`: nessuna collisione con la v1.2.4.
- Preset corretti (nessun Disco residuo); grafici Rete/Disco in auto-scala in tutti i
  layout; stile Scalini realmente implementato.
- Semantica AI: mese di calendario UTC per OpenAI/Anthropic, settimana ultimi 7 giorni,
  valuta DeepSeek coerente con il saldo, budget per provider, nessun fallback a
  DeepSeek spento, verifica token fail-closed.
- Dettagli e refresh accessibili come Button; popup con aggiornamento live; menu
  contestuale e tray fedeli con voci allineate ai preset.
- Leggere i token Codex/Claude con limiti, cache e potatura; scansione AI solo con
  widget/provider richiesti.
- Performance: sampler fuori dal thread UI, niente WMI, viste persistenti, cache di
  rendering. Misure: CPU −17,5%, working set −8,2%, memoria privata −9,6%, handle
  −11,8%; tick 1,25–2,3 ms senza dettagli; avvio a freddo 1,1–1,3 s.

### Rimosso (scelte di sicurezza)

- WebView2, profilo browser persistente, hook JS su fetch/XHR e acquisizione automatica
  del token di sessione DeepSeek. Resta il token manuale con verifica.
- WMI/System.Management e relativi package.
- Aggiornamento automatico non firmato, verifica hash facoltativa, `--update-silent`,
  download in `%TEMP%` con nome prevedibile.
- Dump JSON grezzi e log di diagnostica in `%TEMP%`; flag di test di produzione.
- Backup `.bak` dei segreti, copia `backup\keys.dat`, `HealStartupPath` automatico.
- Vecchi sorgenti e cartella `Setup/` sostituiti dalla nuova struttura (restano in git
  su `main`/`v1.2.4`).

### Note

- La build consegnata ha gli aggiornamenti automatici disattivati (canale non
  configurato). Per abilitarli servono feed HTTPS e chiave pubblica in build.
- Gli artefatti non hanno firma Authenticode commerciale; la fiducia degli aggiornamenti
  è nel manifest P-256. Dettagli e rischi residui in [docs/SICUREZZA.md](docs/SICUREZZA.md).
