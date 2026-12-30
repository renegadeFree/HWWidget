# HW Widget Rs 2.1.0

Widget di monitoraggio per Windows 11 con materiale Acrylic/Mica, grafici in tempo reale,
cinque layout fedeli alla versione classica e un nuovo Hub di controllo — «Banco di misura».

Questa è la riscrittura completa di HW Widget in **Rust + Tauri 2**: sostituisce
l'implementazione .NET 10/WPF della 2.0.0, che resta nel repository (`src/`, `tests/`,
`tools/`) solo come storico. L'applicazione pubblicata è `HWWidgetRs.exe` (sorgenti in
[`rust/`](rust/README.md)).

- **Ramo**: `fork/hwwidget-next` (la versione classica resta su `main`, tag `v1.2.4`).
- **Prodotto**: HW Widget Rs 2.1.0 · `HWWidgetRs.exe` · Rust 1.92 + Tauri 2 + WebView2 locale.
- **Dati**: `%LOCALAPPDATA%\HWWidgetRs`, isolati dalla vecchia HWWidget (override `--data-dir`).
- **Primo avvio**: se il profilo è nuovo, importa automaticamente i **soli widget** da
  `%APPDATA%\HWWidget` (colori, layout, posizioni, scala; chiavi, backup e preferenze esclusi).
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
vengono importati automaticamente: stessa disposizione sul monitor, stessi colori, layout,
scala e grafici. Un profilo già esistente non viene mai sovrascritto; per riimportare a mano
usare `--import-legacy [--force]`.

## Cosa c'è nella 2.1.0

| Area | Cosa fa |
|---|---|
| Sensori | CPU (uso, frequenza, core), GPU NVIDIA via NVML (uso, VRAM, temp, watt), RAM con velocità SMBIOS, disco, rete; grafici Area/Linea/Barre/Scalini da 30 s a 10 min |
| Layout | Righe compatte, Card per elemento, Tessere, Pannello, Pannello + grafici |
| Fedeltà classica | angoli arrotondati DWM + Acrylic legacy con tint; nessun bordo quadro; colori personalizzati solo in Pannello/Pannello+grafici; i grafici si dividono lo spazio extra al ridimensionamento (`_extraGraph`); posizione salvata come monitor + offset |
| Hub | «Banco di misura»: Plancia, Widget (editor con palco 1:1), Aggiungi, Aspetto, AI & provider, Impostazioni; tema chiaro/scuro, accento, scala, lingua IT/EN |
| Widget | drag, ridimensionamento, adatta altezza, tema, materiali, opacità, scala, colori, popup dettagli, menu contestuale |
| AI | DeepSeek (saldo ufficiale + token/uso/costi/giorno), OpenAI/Anthropic costi mese/settimana, token dai log CLI Codex/Claude, budget per provider |
| Shell | tray, doppio clic Hub, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, click-through/HUD per widget |
| Sicurezza | WebView solo asset locali con CSP; HTTPS fisso nel backend; DPAPI; risposte max 4 MB; nessun dump di segreti; aggiornamenti spenti |

## Build

Serve Windows 10/11 x64 con WebView2 Runtime, Rust 1.92 (toolchain MSVC) e Visual Studio
Build Tools. In questo ambiente Rust è in `%USERPROFILE%\.cargo\bin`.

```powershell
cd rust
.\build.ps1 -Target all      # test + release + selftest → dist\HWWidgetRs.exe + SHA-256
```

Comandi utili: `-Target check|test|build|selftest`. Dettagli e note sul pinning di Rust 1.92
in [rust/README.md](rust/README.md).

## Uso

```text
HWWidgetRs.exe [--hub] [--data-dir <cartella>]
HWWidgetRs.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
HWWidgetRs.exe --selftest
HWWidgetRs.exe --version
```

- Avvio normale: tray + widget configurati. Clic sinistro sul tray: mostra/nascondi; doppio clic: Hub; tasto destro: menu (Hub, mostra/nascondi, HUD, esci).
- `--hub` apre l'Hub (anche nell'istanza già attiva tramite single-instance).
- `--import-legacy` importa **solo i widget** da `%APPDATA%\HWWidget`; non copia chiavi, backup o profili. `--force` sovrascrive.
- `--data-dir` isola dati e istanza (utile per profili separati e test).
- `--selftest` esegue 13 controlli offline in una cartella temporanea rimossa al termine.
- HUD/clic attraverso: lo stato vive in ogni widget (`clickThrough`), come nella classica. `Ctrl+Alt+H` (o `Ctrl+Shift+H`) inverte tutti i widget aperti; il tray imposta tutti; il menu contestuale del widget toggla solo quel widget.

## Note, differenze e limiti dichiarati

- **WebView2** è un prerequisito runtime (presente su Windows 11); gli asset UI sono locali, con CSP `default-src 'self'` e nessuna rete dal frontend.
- **Segreti**: nuovo formato `HWR1`, nessuna migrazione automatica delle chiavi dalla vecchia app; il token di utilizzo DeepSeek si incolla a mano in **Hub → AI & provider** e viene verificato fail-closed.
- **Widget senza attivazione**: come la classica usano `WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE` per evitare il bordo accento di Windows; il menu contestuale funziona col mouse, `Esc`/tastiera non raggiungono la finestra del widget. L'Hub resta una finestra normale.
- **`keepOnDesktop`/Win+D** non è applicato; posizione (monitor + offset area di lavoro) e dimensioni sono persistenti e il ripristino multi-monitor è verificato.
- **GPU**: solo NVIDIA via NVML; su AMD/Intel la sezione GPU mostra `n/d`.
- **Disco**: il tasso somma i volumi (possibile doppio conteggio su partizioni dello stesso disco).
- **Aggiornamenti** automatici spenti in questa build (nessun feed né chiave); nessun installer: si distribuisce l'eseguibile.
- **Firma**: binario non firmato Authenticode.
- **Localizzazione**: IT/EN per le nuove superfici; le altre lingue storiche non sono tradotte in questa iterazione.

## Sicurezza

- Chiavi e token stanno solo in `secrets.dat` (DPAPI CurrentUser + entropia); nessun `.bak`, nessuna copia in chiaro, mai restituiti al frontend (solo flag di presenza).
- La WebView2 renderizza **solo** asset locali (`rust/ui/`); tutte le richieste di rete sono nel backend Rust verso endpoint fissi HTTPS, senza redirect automatici.
- `--import-legacy` e l'auto-import al primo avvio copiano solo i JSON dei widget; chiavi e profili della vecchia app non vengono toccati.
- Limite dichiarato: DPAPI e ACL non isolano da malware che gira nello stesso account. Dettagli e rischi residui in [SECURITY.md](SECURITY.md) e [docs/REWRITE/05_SICUREZZA.md](docs/REWRITE/05_SICUREZZA.md).

## Struttura

```text
rust/                     applicazione 2.1.0 (Rust + Tauri 2)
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
