# Sicurezza — HW Widget Rs 2.1.0

Modello di minaccia, controlli e rischi residui completi sono in
[docs/REWRITE/05_SICUREZZA.md](docs/REWRITE/05_SICUREZZA.md).

In breve:

- **WebView locale**: la UI (Hub e widget) carica solo asset incorporati in `rust/ui/` con
  CSP `default-src 'self'`; nessuna risorsa remota, nessun webfont, nessuna rete dal
  frontend. Tutte le chiamate HTTPS stanno nel backend Rust verso endpoint fissi.
- **Segreti**: solo in `%LOCALAPPDATA%\HWWidgetRs\secrets.dat` (`HWR1` + DPAPI CurrentUser +
  entropia applicativa), senza backup né copie in chiaro. Il frontend vede solo flag di
  presenza; i campi vuoti mantengono il valore salvato.
- **DeepSeek**: il saldo usa l'API key ufficiale; il token di utilizzo (API interne della
  dashboard) si incolla a mano in **Hub → AI & provider**, viene verificato fail-closed e
  salvato cifrato. Nessun cookie, nessun profilo WebView usato per l'autenticazione.
- **Rete**: HTTPS verso host fissi, nessun redirect automatico, risposte max 4 MB, timeout
  20 s, nessun header di autenticazione su host diversi, nessun dump di risposte o segreti.
- **Dati locali**: `%LOCALAPPDATA%\HWWidgetRs`; scrittura atomica con backup `.bak` solo per
  le impostazioni. Al primo avvio su profilo nuovo (o con `--import-legacy`) vengono letti i
  soli `settings*.json` di `%APPDATA%\HWWidget`: chiavi (`keys.dat`), backup e profili non
  vengono letti né copiati. Un profilo esistente non viene mai sovrascritto.
- **Win32/FFI**: `native_win.rs` usa solo API di sistema (DWM, user32, monitor) per angoli,
  materiali e stile finestra; `SetWindowCompositionAttribute` è risolto a runtime.
- **Aggiornamenti**: canale spento in questa build (nessun feed né chiave); nessun
  auto-update non firmato. Binario non firmato Authenticode.
- **Limite dichiarato**: DPAPI e ACL non isolano da codice malevolo che gira nello stesso
  account.

Per segnalare una vulnerabilità: non aprire issue pubbliche con dettagli sfruttabili; usa il
canale privato del repository (GitHub Security Advisory).
