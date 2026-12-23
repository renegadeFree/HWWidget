# Sicurezza — HW Widget Next

La politica e il modello di minaccia completi sono in
[docs/SICUREZZA.md](docs/SICUREZZA.md).

In breve:

- nessuna raccolta automatica di cookie/token di sessione e nessun WebView2: il token
  di utilizzo DeepSeek, se serve, si inserisce a mano ed è cifrato con DPAPI;
- segreti solo in `%LOCALAPPDATA%\HWWidgetNext\secrets.dat`, senza backup né copie;
- aggiornamenti automatici **spenti** salvo canale firmato ECDSA P-256 configurato in
  build (manifest + SHA-256 + allowlist host + niente redirect automatici);
- nessun dump di risposte/segreti in `%TEMP%`, nessun log di token;
- .NET 10 LTS, zero pacchetti NuGet di terze parti, niente WMI;
- installer per-utente `asInvoker`, atomico, con verifica del payload.

Per segnalare una vulnerabilità: non aprire issue pubbliche con dettagli sfruttabili;
usa un canale privato del repository del fork (GitHub Security Advisory) una volta
pubblicato. In questo fork locale non è configurato un contatto esterno.
