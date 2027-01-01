# HW Widget Rs

**Widget di monitoraggio per Windows 11** — sensori in tempo reale, AI e DeepSeek, vetro Acrylic/Mica e un hub di controllo «Banco di misura».
Riscrittura completa in **Rust + Tauri 2** di HW Widget (la versione classica .NET/WPF resta sul ramo [`main`](https://github.com/renegadeFree/HWWidget/tree/main), tag `v1.2.4`, come storico).

[![Versione](https://img.shields.io/badge/versione-2.8.1-4CC2FF)](CHANGELOG.md)
[![Piattaforma](https://img.shields.io/badge/Windows-10%2F11%20x64-0078D4)](#download-e-installazione)
[![Stack](https://img.shields.io/badge/Rust%201.92-%C2%B7%20Tauri%202-F74C00)](rust/README.md)
[![Test](https://img.shields.io/badge/test-84%20passati-2EA043)](docs/REWRITE/06_VERIFICA.md)

[![Scarica l'ultima versione](https://img.shields.io/badge/Scarica-HWWidgetRs.exe-4CC2FF?style=for-the-badge)](https://github.com/renegadeFree/HWWidget/releases/latest)
[![Release](https://img.shields.io/badge/Release-note%20e%20SHA--256-6B7280?style=for-the-badge)](https://github.com/renegadeFree/HWWidget/releases/latest)

![HW Widget Rs — i due widget sul desktop, angoli arrotondati a 20 px](docs/showcase/hero-widgets.png)

> I due widget reali: `TUTTO` (CPU, GPU, RAM, disco, rete) e `Deepseek` (saldo, uso, costi, grafico), con il vetro Acrylic e gli angoli arrotondati adattivi di Windhawk/Windows.

---

## Correzioni 2.8.1

- **DeepSeek, grafico «Consumo» a cavallo di mese/anno**: ora mostra gli **ultimi 7 giorni reali fino a oggi** — il 1º gennaio 2027: 26/12, 27/12, 28/12, 29/12, 30/12, 31/12, 1/1 — invece dei giorni futuri del mese a zero. Se la finestra attraversa mese/anno, il backend legge anche i giorni del mese precedente (solo per il grafico); «Oggi», «Mese», modelli e saldo restano del mese corrente. Dettagli nel [CHANGELOG](CHANGELOG.md).

<img src="docs/showcase/widget-deepseek.png" width="322" alt="Widget DeepSeek: grafico Consumo con 26/12–1/1" />

## Novità 2.8.0 — Angoli arrotondati adattivi

Il pannello del widget ora **segue il raggio di stondatura di Windows/Windhawk**, invece di avere un raggio fisso:
con il mod [`custom-corner-radius`](https://windhawk.net/mods/custom-corner-radius) a 20 px (come su questo PC) bordo e vetro combaciano — un solo arco, senza il doppio bordo interno.

- **Rilevamento automatico**: l'app legge le impostazioni del mod (processo Windhawk, `userprofile.json`, registro `custom-corner-radius`: `radius`, `smallRadius`, `perCornerRadius`, `excludedPrograms`) e, senza Windhawk, usa i default di Windows (8/4). Ricontrolla ogni 2 s: **quando cambi la stondatura, i widget si aggiornano da soli** senza riavviare.
- **Per tutti i widget** — Hub → Aspetto → *Angoli dei widget*: **Automatico** (segue Windhawk/Windows) oppure **Personalizzato** 0–40 px, con la riga «Rilevato: Windhawk · raggio 20 px (piccolo 4 px)» e un avviso se il valore non combacia col vetro.
- **Per un singolo widget** — menu contestuale → **Angoli arrotondati** (Come globale · Arrotondato · Piccolo · Squadrato) oppure Hub → editor → Comportamento → interruttore «Come il globale» + slider 0–40 px.
- Anche il **sottomenu del menu** (finestra a sé), il campione dell'Hub, il palco dell'editor e le miniature seguono lo stesso raggio.

![Confronto angoli: 20 px automatico (Windhawk), 4 px raggio piccolo, 0 px squadrato](docs/showcase/angoli-confronto.png)

> Zoom ×8 dell'angolo alto-sinistro del widget `Deepseek`: **20 px** (Windhawk, automatico) · **4 px** (raggio piccolo) · **0 px** (squadrato). I tre raggi che il vetro di Windows sa applicare; sopra, i due widget reali a 20 px.

**Limiti**: Windows/DWM sa applicare solo `0`, il raggio piccolo (4 px) o il raggio grande (20 px); un valore personalizzato diverso arrotonda il pannello ma il vetro resta al raggio DWM più vicino (l'Hub avvisa). `perCornerRadius` non è replicato angolo per angolo (si usa il massimo). Solo Windows.

| Menu contestuale → Angoli arrotondati | Hub → Aspetto → Angoli dei widget |
|:---:|:---:|
| ![Menu Angoli arrotondati](docs/showcase/menu-angoli.png) | ![Aspetto, angoli](docs/showcase/hub-aspetto.png) |

![Editor widget, sezione Angoli arrotondati](docs/showcase/hub-editor-angoli.png)

> Editor del widget → Comportamento: «Come il globale (20 px)» spento → override solo per questo widget, con anteprima 1:1.

---

## Vetrina — Hub «Banco di misura»

![Hub — Plancia](docs/showcase/hub-plancia.png)

> **Plancia**: letture di sistema in tempo reale, anteprima del widget selezionato, canali (widget visibili/nascosti), stato dei provider AI.

| Editor del widget (palco 1:1) | Aggiungi widget (8 preset con miniature vive) |
|:---:|:---:|
| ![Editor widget](docs/showcase/hub-editor.png) | ![Aggiungi widget](docs/showcase/hub-aggiungi.png) |

| AI & provider | Impostazioni |
|:---:|:---:|
| ![AI & provider](docs/showcase/hub-ai.png) | ![Impostazioni](docs/showcase/hub-impostazioni.png) |

| Plancia — tema chiaro | Aspetto — tema chiaro |
|:---:|:---:|
| ![Plancia chiara](docs/showcase/hub-plancia-chiaro.png) | ![Aspetto chiaro](docs/showcase/hub-aspetto-chiaro.png) |

## Vetrina — widget

| `TUTTO` — pannello con grafici | `Deepseek` — saldo, uso e costi |
|:---:|:---:|
| ![Widget TUTTO](docs/showcase/widget-tutto.png) | ![Widget DeepSeek](docs/showcase/widget-deepseek.png) |

- **5 layout**: righe compatte, card per elemento, tessere, pannello a sezioni, pannello con grafici. **8 preset** pronti (TUTTO, CPU+GPU, CPU, GPU, RAM, rete, disco, DeepSeek).
- **Grafici** Area/Linea/Barre/Scalini, 30 s → 10 min, aggiornamento 0,5/1/2 s, auto-scala; allargando il widget i grafici si dividono lo spazio extra.
- **Metriche estese** per widget (opzionale): frequenza e watt di CPU/GPU, temperatura e RPM del disco, GB della RAM, link della rete.
- **Colori personalizzati** per elemento (Pannello/Pannello+grafici), temi chiaro/scuro/sistema, materiali Acrylic sfocato, Mica, Mica Alt, Acrylic DWM o pannello pieno, opacità e scala.
- **Menu contestuale** (tasto destro, anche in HUD/clic attraverso): Porta in primo piano, Adatta altezza, Blocca posizione e dimensioni, Layout, Grafica, Tema, Posizione, **Angoli arrotondati**, HUD, Apri Hub, Chiudi widget. I sottomenu si aprono in una finestra popup separata accanto al menu.
- **Movimento**: drag del corpo, ridimensionamento dai bordi/angoli (0–10 px, tutto JS) o dalla maniglia; posizione salvata per monitor + offset; «Tieni sul desktop (Win+D)»; «Sempre in primo piano»; **HUD** con clic attraverso (`Ctrl+Alt+H`).

---

## Funzionalità

| Area | Cosa fa |
|---|---|
| **Sensori** | CPU (uso, frequenza, 24 core, **potenza in watt** da PDH `\Energy Meter(*)\Power`), GPU NVIDIA via NVML (uso, VRAM, temperatura, watt, clock), RAM (uso, GB, velocità SMBIOS), disco (lettura/scrittura, **temperatura del disco di sistema**, RPM solo con SMART admin → `n/d`), rete (upload/download, link, interfacce) |
| **Grafici** | Canvas 2D nativo, stili Area/Linea/Barre/Scalini, 30 s → 10 min, auto-scala, gradiente; serie doppie rete/disco; barre giornaliere DeepSeek |
| **Angoli arrotondati** | **2.8.0**: rilevamento Windhawk `custom-corner-radius` / Windows, watcher ogni 2 s, automatico o manuale 0–40 px, override per widget (menu, editor), popup e anteprime allineati |
| **Hub** | «Banco di misura»: **Plancia**, **Widget** (editor con palco 1:1), **Aggiungi**, **Aspetto**, **AI & provider**, **Impostazioni**; tema chiaro/scuro/sistema, accento, scala UI, italiano/inglese |
| **Widget** | 5 layout, 8 preset, colori, temi, materiali, opacità, scala, metriche estese, menu contestuale con popup del sottomenu, drag/resize JS, altezza automatica/adatta, posizione multi-monitor, topmost, tieni sul desktop, HUD |
| **AI** | **DeepSeek**: saldo ufficiale + token/uso/costi/giorno con grafico «Consumo» (ultimi 7 giorni reali fino a oggi, anche a cavallo di mese/anno); timeout dedicato 90 s per l'endpoint costi, ultima lettura conservata con avviso «dati non aggiornati · ultimo aggiornamento HH:mm», retry con backoff; **OpenAI/Anthropic**: costi mese/settimana; token dai log locali Codex/Claude; budget per provider; import una-tantum delle chiavi dalla versione classica |
| **Shell** | Tray (mostra/nascondi, Hub, HUD, esci), doppio clic Hub, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, **aggiornamenti automatici firmati** |
| **Sicurezza** | WebView solo asset locali con CSP; HTTPS fisso nel backend; DPAPI per i segreti; risposte max 4 MB; nessun dump di segreti; aggiornamenti verificati con SHA-256 + firma ECDSA P-256 |

---

## Download e installazione

Serve **Windows 10/11 x64** con **WebView2 Runtime** (già presente su Windows 11). Nessun privilegio amministratore.

1. Scarica l'ultima release da [**Releases → latest**](https://github.com/renegadeFree/HWWidget/releases/latest):
   - `HWWidgetRs.exe` ([download diretto](https://github.com/renegadeFree/HWWidget/releases/latest/download/HWWidgetRs.exe))
   - `HWWidgetRs.exe.sha256` per la verifica dell'hash
   - `update.json` (manifest firmato, usato dall'aggiornamento automatico)
2. Verifica l'hash (opzionale ma consigliato):

   ```powershell
   Get-FileHash .\HWWidgetRs.exe -Algorithm SHA256
   ```

3. Avvia `HWWidgetRs.exe`. Dalla 2.2.0 in poi l'app si aggiorna da sola (controllo all'avvio e ogni 6 ore, download, verifica **SHA-256 + firma ECDSA P-256**, riavvio), disattivabile da **Hub → Impostazioni → Aggiornamenti**.
4. Installazione per-utente opzionale (copia in `%LOCALAPPDATA%\Programs\HWWidgetRs`, collegamento Start, autostart):

   ```powershell
   cd rust
   .\scripts\install.ps1
   ```

- **Dati**: `%LOCALAPPDATA%\HWWidgetRs` (`widgets/settings*.json`, `preferences.json`, `secrets.dat`), isolati dalla vecchia HWWidget; `--data-dir <cartella>` per un profilo separato.
- **Segreti**: `secrets.dat` = `HWR1` + DPAPI CurrentUser + entropia; nessun backup, mai restituiti alla UI.
- **Primo avvio**: se il profilo è nuovo, importa automaticamente i widget da `%APPDATA%\HWWidget` (sbloccati) e, una sola volta, le chiavi della versione classica se il nuovo profilo non ha una chiave DeepSeek valida.
- **Firma**: il binario non è firmato Authenticode (nessun certificato CA disponibile); l'autenticità è garantita dalla firma di release P-256 verificata dall'updater. Al primo download Windows SmartScreen può chiedere conferma.
- **Versione classica**: il codice .NET 10/WPF (v1.2.4) resta sul ramo [`main`](https://github.com/renegadeFree/HWWidget/tree/main) come storico.

---

## Uso rapido

- **Tray**: clic sinistro mostra/nascondi i widget; doppio clic apre l'Hub; tasto destro = menu (Hub, mostra/nascondi, HUD, esci).
- **Widget**: tasto destro per il menu contestuale; da sbloccati si trascina il corpo e si ridimensiona da bordi/angoli o maniglia; «Angoli arrotondati» per il singolo widget.
- **HUD / clic attraverso**: `Ctrl+Alt+H` (o `Ctrl+Shift+H`) inverte tutti i widget; col tasto destro sopra un widget in HUD il menu funziona comunque (solo su quel widget).
- **Angoli dei widget**: Hub → **Aspetto** → *Angoli dei widget* → **Automatico** (segue Windhawk/Windows) o **Personalizzato** 0–40 px; «Ripristina aspetto» torna ad Automatico. Per il singolo widget: menu contestuale → *Angoli arrotondati*, oppure **Hub → Widget → Comportamento**.
- **AI**: Hub → **AI & provider** per chiavi, verifica e stato letture; il token d'uso di DeepSeek è manuale (nessuna acquisizione automatica di cookie/token).
- **CLI**: `HWWidgetRs.exe [--hub] [--data-dir <cartella>]`, `--import-legacy [--legacy-dir <cartella>] [--force]`, `--selftest`, `--version`.

---

## Limiti dichiarati

- **WebView2** è un prerequisito runtime; gli asset UI sono locali con CSP `default-src 'self'` e nessuna rete dal frontend.
- **Angoli arrotondati**: DWM applica solo `0`, `smallRadius` o `radius`; un valore personalizzato diverso arrotonda solo il pannello (l'Hub avvisa). `perCornerRadius` di Windhawk non è replicato per angolo (si usa il massimo). Se si usa un altro strumento che cambia il raggio in modo non rilevabile, il pannello non lo segue. Solo Windows.
- **Hardware**: GPU solo NVIDIA via NVML (AMD/Intel → `n/d`); temperatura CPU non disponibile senza sensori kernel (nessun driver aggiuntivo); RPM del disco richiede SMART/ATA con privilegi amministrativi e non esiste per NVMe; il tasso disco somma i volumi.
- **AI**: le API di uso/costi di DeepSeek sono interne e non ufficiali (possono cambiare); il token di sessione va reincollato quando scade. OpenAI/Anthropic richiedono chiavi con permessi di fatturazione. I costi possono essere conservati «non aggiornati» fino al successo del tentativo successivo (con avviso e orario dell'ultima lettura). Il grafico «Consumo» copre gli ultimi 7 giorni locali fino a oggi; nei primi 6 giorni del mese il backend legge anche il mese precedente (best-effort, timeout 20 s) per non perdere i giorni a cavallo di mese/anno; i giorni futuri del mese non sono mostrati.
- **Localizzazione**: italiano e inglese per le nuove superfici (le altre lingue storiche non sono tradotte in questa iterazione).
- **Aggiornamenti**: la 2.2.0 va installata manualmente una volta (le versioni precedenti non hanno l'updater); dalla 2.2.0 in poi gli aggiornamenti automatici funzionano. Nessun installer MSI.
- **Firma**: nessuna firma Authenticode (manca un certificato CA); la fiducia è nella firma di release P-256. La chiave privata di firma non è nel repository.

Dettagli e misure complete in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

---

## Sviluppo

Serve Windows 10/11 x64 con WebView2 Runtime, Rust 1.92 (toolchain MSVC) e Visual Studio Build Tools.

```powershell
cd rust
.\build.ps1 -Target check      # cargo check
.\build.ps1 -Target test       # 84 test unitari offline
.\build.ps1 -Target all        # test + release + selftest → dist\HWWidgetRs.exe + SHA-256
.\build.ps1 -Target selftest   # 13 controlli offline dell'eseguibile
```

Per pubblicare una release: `build.ps1 -Target all` → `scripts\sign-release.ps1 -Exe dist\HWWidgetRs.exe -Version X.Y.Z -Notes "…"` → commit/tag/push → `scripts\publish-release.ps1 -Version X.Y.Z -NotesFile <note.md>`.

```text
rust/                     applicazione 2.8.1 (Rust + Tauri 2)
  src-tauri/src/          backend: sensori, AI, store, finestre, DWM, corners, updater, selftest
  ui/                     Hub «Banco di misura» + widget + renderer condiviso + shared/corners.js
  scripts/                build, firma, pubblicazione release, installazione per-utente
docs/REWRITE/             piano, specifica, design Hub, contratto, architettura, sicurezza, verifica
docs/REWRITE/screenshots/ evidenze delle versioni (inclusi gli screenshot 2.8.0–2.8.1)
docs/showcase/            immagini della vetrina (README e release)
src/, tests/, tools/      implementazione .NET 10 della 2.0.0, conservata come storico
```

- **Percorso della stondatura**: `corners.rs` (rilevamento, raggio effettivo, watcher) → `windows.rs` (preferenza DWM) → `native_win.rs` (`DWMWA_WINDOW_CORNER_PREFERENCE`); lato UI `ui/shared/corners.js` (stessa regola: override → globale → rilevato), `widget.js`/`widget.css` (`--wv-radius`), `submenu.js`, `hub.js`.
- **Dati e confini**: `store.rs` (JSON atomico + `.bak`), `secrets.rs` (DPAPI), `state.rs` (stato condiviso), `ai/` (HTTP fisso HTTPS, DeepSeek/OpenAI/Anthropic/CLI), `update.rs` (firma ECDSA P-256, SHA-256, stage-swap).

---

## Documentazione

- [CHANGELOG.md](CHANGELOG.md) — novità e correzioni di ogni versione.
- [rust/README.md](rust/README.md) — funzionalità, build, uso, struttura e limiti dell'app Rust.
- [docs/REWRITE/00_PIANO.md](docs/REWRITE/00_PIANO.md) — analisi, scelte, piano e criteri di accettazione.
- [docs/REWRITE/01_SPEC_FUNZIONALE.md](docs/REWRITE/01_SPEC_FUNZIONALE.md) — specifica funzionale.
- [docs/REWRITE/02_DESIGN_HUB.md](docs/REWRITE/02_DESIGN_HUB.md) — design dell'Hub.
- [docs/REWRITE/03_CONTRATTO_TECNICO.md](docs/REWRITE/03_CONTRATTO_TECNICO.md) — comandi Tauri, eventi, forme JSON.
- [docs/REWRITE/04_ARCHITETTURA.md](docs/REWRITE/04_ARCHITETTURA.md) — moduli, flussi, scelte tecniche.
- [docs/REWRITE/05_SICUREZZA.md](docs/REWRITE/05_SICUREZZA.md) — modello di minaccia, controlli, rischi residui.
- [docs/REWRITE/06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md) — test, misure, screenshot e limiti delle prove.
