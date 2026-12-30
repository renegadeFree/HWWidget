# HW Widget Rs

Riscrittura da zero di **HW Widget Next** in **Rust + Tauri 2**: widget di monitoraggio per Windows 11 con materiale Acrylic/Mica, grafici in tempo reale, cinque layout fedeli all'originale e un **nuovo Hub di controllo** — «Banco di misura» — interamente ridisegnato.

- **Prodotto**: HW Widget Rs 2.1.0 · `HWWidgetRs.exe` · Rust 1.92 + Tauri 2 + WebView2 locale.
- **Dati**: `%LOCALAPPDATA%\HWWidgetRs`, isolati dalla vecchia HWWidget (override `--data-dir`).
- **Primo avvio**: se il profilo è nuovo e esiste `%APPDATA%\HWWidget`, vengono importati automaticamente i **soli widget** della HWWidget classica (stessi colori, layout, posizioni, scala; chiavi, backup e preferenze esclusi).
- **Segreti**: `%LOCALAPPDATA%\HWWidgetRs\secrets.dat` (magic `HWR1` + DPAPI CurrentUser + entropia applicativa). Nessun backup.
- **UI**: asset locali in `ui/`, CSP senza rete; tutte le chiamate HTTPS stanno nel backend Rust.
- **Documentazione**: [piano](../docs/REWRITE/00_PIANO.md) · [spec funzionale](../docs/REWRITE/01_SPEC_FUNZIONALE.md) · [design Hub](../docs/REWRITE/02_DESIGN_HUB.md) · [contratto tecnico](../docs/REWRITE/03_CONTRATTO_TECNICO.md).

## Funzionalità

| Area | Cosa fa |
|---|---|
| Rete | upload/download dell'adattatore attivo, link, grafici; elenco interfacce |
| CPU | utilizzo, frequenza, nome; dettaglio per core |
| GPU | utilizzo, VRAM, temperatura, watt, clock da NVML (senza driver NVIDIA: `n/d`) |
| RAM | utilizzo e velocità configurata (SMBIOS), senza WMI |
| Disco | lettura/scrittura e volumi |
| Grafici | Area, Linea, Barre, Scalini; 30 s → 10 min; 0,5/1/2 s; auto-scala; gradiente |
| Layout | Righe compatte, Card per elemento, Tessere, Pannello, Pannello + grafici |
| Hub | «Banco di misura»: Plancia, editor Widget con palco 1:1, Aggiungi con miniature vive, Aspetto, AI & provider, Impostazioni |
| Widget | drag, ridimensionamento, adatta altezza, posizione persistente (monitor + offset), angoli arrotondati nativi, tema, materiali, colori, opacità, scala, menu contestuale |
| AI | DeepSeek saldo + uso/costi (token manuale), OpenAI/Anthropic costi mese/settimana, token dai log locali Codex/Claude, budget per provider |
| Shell | tray, doppio clic Hub, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, click-through/HUD per widget |
| Sicurezza | DPAPI, niente segreti in UI/log, HTTPS fisso, no redirect, risposte max 4 MB, timeout 20 s, solo widget importati dal legacy |

## Requisiti e build

Serve Windows 10/11 x64 con WebView2 Runtime (presente su Windows 11), Rust 1.92 (toolchain MSVC) e Visual Studio Build Tools. In questo ambiente Rust è in `%USERPROFILE%\.cargo\bin`.

```powershell
# Controllo rapido
.\build.ps1 -Target check

# Test unitari (offline, senza rete né hardware obbligatorio)
.\build.ps1 -Target test

# Build release → dist\HWWidgetRs.exe + SHA-256
.\build.ps1 -Target build

# Test + build + selftest
.\build.ps1 -Target all

# Selftest offline dell'eseguibile
.\build.ps1 -Target selftest
```

Comandi equivalenti:

```powershell
cargo test --manifest-path src-tauri\Cargo.toml
cargo build --release --manifest-path src-tauri\Cargo.toml
Copy-Item src-tauri\target\release\hwwidget.exe dist\HWWidgetRs.exe
```

> **Nota Rust 1.92**: `Cargo.lock` fissa `cargo-platform 0.3.3` (l'ultima richiede Rust 1.97). Non eseguire `cargo update` globale senza ricontrollare; se il lock viene rigenerato, usare `cargo update cargo-platform --precise 0.3.3`.

## Uso

```text
HWWidgetRs.exe [--hub] [--data-dir <cartella>]
HWWidgetRs.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
HWWidgetRs.exe --selftest
HWWidgetRs.exe --version
```

- Avvio normale: tray + widget configurati. Clic sinistro sul tray: mostra/nascondi; doppio clic: Hub; tasto destro: menu (Hub, mostra/nascondi, HUD, esci).
- `--hub` apre l'Hub (anche nell'istanza già attiva tramite single-instance).
- Al primo avvio con profilo nuovo i widget della HWWidget classica presenti in `%APPDATA%\HWWidget` vengono importati automaticamente (solo widget, mai chiavi o backup). Un profilo già esistente non viene mai sovrascritto; per riimportare a mano usare `--import-legacy`.
- `--import-legacy` importa **solo i widget** da `%APPDATA%\HWWidget` (posizione, layout, colori, scala, grafici); non copia chiavi, backup o profili. `--force` sovrascrive.
- `--data-dir` isola dati e istanza (utile per profili separati e test).
- `--selftest` esegue controlli offline in una cartella temporanea rimossa al termine.
- HUD/clic attraverso: lo stato vive in ogni widget (`clickThrough`), come nella versione classica. `Ctrl+Alt+H` (oppure `Ctrl+Shift+H`) inverte tutti i widget aperti; il tray imposta tutti; il menu contestuale del widget attiva/disattiva solo quel widget. In HUD i widget non ricevono clic, il tray resta accessibile.

### Configurazione AI e DeepSeek

In **Hub → AI & provider**:

- **DeepSeek API key** (ufficiale, solo `/user/balance`): per il saldo.
- **Token di utilizzo DeepSeek** (opzionale, API interne dashboard): per token, cache, spesa di oggi/mese e grafico. Prendilo da `https://platform.deepseek.com/` → F12 → Console → `JSON.parse(localStorage.userToken).value`, incollalo e premi **Verifica e salva**. È una credenziale di sessione: non condividerla e cancellala quando non serve. Non viene raccolta automaticamente (nessuna WebView sul sito, nessun cookie, nessun hook JS).
- **OpenAI admin key** / **Anthropic admin key** (opzionali): spese del mese corrente UTC e ultimi 7 giorni tramite API di fatturazione; servono permessi admin/billing.
- **Token Codex/Claude**: letti in locale dai log delle rispettive CLI, senza chiavi.
- I budget mensili (USD) sono per widget (`config.aiBudgets`), modificabili in AI & provider o nella pagina del widget; il refresh AI è 5/15/60/180 min o manuale.

## Struttura

```text
rust/
  build.ps1                   build / test / selftest / dist
  src-tauri/
    Cargo.toml, Cargo.lock    dipendenze pinned per Rust 1.92
    tauri.conf.json           finestre, CSP, bundle, frontendDist
    capabilities/default.json permessi minimi (core + drag)
    icons/                    icona app (generata da scripts/make_icon.py)
    src/
      main.rs                 CLI, tray, hotkey, finestre, eventi, thread sensori
      commands.rs             IPC allowlist (bootstrap, widget CRUD, prefs, segreti, AI, HUD)
      state.rs                AppState condiviso
      model.rs                WidgetConfig schema 2, preset, sanitizzazione
      store.rs                persistenza atomica, backup, preferenze, import legacy
      secrets.rs              DPAPI CurrentUser + entropia, nessun backup
      sensors/mod.rs          CPU, GPU (NVML), RAM (SMBIOS), disco, rete, storico
      ai/                     DeepSeek, OpenAI/Anthropic, log CLI, HTTP fail-closed
      windows.rs, native_win.rs (DWM/Acrylic legacy, stile finestra, monitor), hud.rs,
      hotkey.rs, autostart.rs, clipboard.rs, ai_task.rs, selftest.rs
  ui/
    hub.html/.css/.js         nuovo Hub «Banco di misura»
    widget.html/.css/.js      finestra widget + menu contestuale
    shared/format.js          formattazioni (unità e soglie C#)
    shared/charts.js          sparkline e barre giornaliere (Canvas 2D)
    shared/widget-renderer.js renderer unico per widget, palco e miniature
  scripts/make_icon.py        generazione icona
docs/REWRITE/                 piano, spec, design, contratto, architettura, verifica
```

## Sicurezza in pratica

- Chiavi e token stanno solo in `secrets.dat` (DPAPI CurrentUser + entropia); nessun `.bak`, nessuna copia in chiaro, mai restituiti al frontend (solo flag di presenza). Le password non vengono precompilate; un campo vuoto mantiene il valore salvato.
- La WebView2 renderizza **solo** asset locali (`ui/`), con CSP `default-src 'self'` e nessuna connessione esterna; tutte le richieste di rete sono nel backend Rust verso endpoint fissi HTTPS.
- Risposte limitate a 4 MB, timeout 20 s, niente redirect automatici, nessun header di autenticazione su host diversi, nessun dump di risposte o segreti nei log.
- `--import-legacy` copia solo i JSON dei widget; chiavi e profili della vecchia app non vengono toccati.
- Aggiornamenti automatici **disattivati** in questa build: nessun feed né chiave pubblica incorporati. La pagina Impostazioni lo dichiara.
- Limite dichiarato: DPAPI e ACL non isolano da malware che gira nello stesso account. Vedi [05_SICUREZZA.md](../docs/REWRITE/05_SICUREZZA.md).

## Limiti dell'iterazione

- WebView2 è un prerequisito runtime (non più binario singolo senza runtime); il guscio e i pannelli del Hub sono opachi, il vetro vive sui widget.
- I segreti usano un nuovo formato `HWR1` e non vengono migrati dalla vecchia app (isolamento deliberato).
- GPU solo NVIDIA via NVML; engine per-engine non esposti (lista vuota); il tasso disco somma i volumi (possibile doppio conteggio su partizioni dello stesso disco).
- Aggiornamenti firmati e installer non inclusi; localizzazione IT/EN per le nuove superfici (le altre 12 lingue storiche non sono tradotte in questa iterazione).
- `keepOnDesktop`/Win+D non è applicato: i widget non restano sopra il desktop quando si preme Win+D. Posizione e dimensioni sono persistite come nella versione classica (monitor + offset relativo all'area di lavoro), quindi il ripristino multi-monitor funziona.
- I widget usano `WS_EX_NOACTIVATE` (come la classica, per evitare il bordo accento di Windows quando sono attivi): il menu contestuale si usa col mouse, `Esc` e la tastiera non raggiungono la finestra del widget; l'Hub resta una finestra normale.

Dettagli e verifiche: [00_PIANO.md](../docs/REWRITE/00_PIANO.md), [04_ARCHITETTURA.md](../docs/REWRITE/04_ARCHITETTURA.md), [06_VERIFICA.md](../docs/REWRITE/06_VERIFICA.md).
