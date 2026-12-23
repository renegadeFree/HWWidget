# Changelog — HW Widget Next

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
