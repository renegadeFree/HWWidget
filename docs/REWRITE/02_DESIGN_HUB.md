# 02 · Direzione visiva e design system del nuovo Hub

> **Progetto**: HWWidget (riscrittura Rust + Tauri, UI locale HTML/CSS/JS, zero risorse remote). **Ambito**: Hub di controllo; i widget conservano l'estetica attuale. **Stato**: proposta di riferimento per l'implementazione. **File**: `docs/REWRITE/02_DESIGN_HUB.md`.

**Fonti usate**: skill `ui-ux-pro-max`, `design-engineering`, `windows-fluent-design`; screenshot `hub-widget.png`, `hub-app.png`, `hub-add.png`, `hub-widget-elements.png`, `widget-panelgraph.png`, `widget-panel.png`, `widget-cards.png`, `widget-tiles.png`, `widget-rows.png`, `live-widget-main.png`, `live-widget-ds.png`, `reference/layouts.png`; codice `Theme.cs`, `HubTheme.cs`, `WidgetConfig.cs`, `WidgetView.cs`, `Sparkline.cs`, `WidgetUi.cs`, `WidgetPresets.cs`, `HubWidgetPage.cs`, `HubOptions.cs`.

---

## 1. Art direction — «Banco di misura»

**Concept.** Il Hub non è un pannello di impostazioni: è il **banco di misura** su cui vivono gli strumenti (i widget). Il widget selezionato sta su un **palco** (anteprima viva 1:1), i widget attivi sono **canali** in una striscia con LED e mini-sparkline, e la finestra stessa si comporta come uno strumento: una **fascia di telemetria** in alto, una **rotaia di tasti** a sinistra, superfici in grafite con bordi hairline e numeri in Cascadia Mono. Il colore forte appartiene solo ai dati (metriche del widget, LED di stato); la UI resta grafite, tipografia e segnali.

**I 5 segni riconoscibili** (se ne togli 3, il concept sparisce):
1. **Fascia di telemetria** (topbar 40px, integrata col titlebar Tauri): marchio `HW` + pagina corrente; a destra CPU/GPU/RAM/Rete in mono 12px, stato `Live · 1 s` / `In pausa` / `Dati non aggiornati da Ns`, pulsante pausa; controlli finestra 46×32. A 900px restano solo stato + pausa.
2. **Rotaia strumenti** (80px; 64px icon-only sotto 1040px): 6 tasti con icona 24 + etichetta 11px sotto (a 64px solo icona + tooltip), indicatore attivo = barra accento 2px a sinistra + fondo `--accent-soft`; in fondo LED motore (`Motore attivo · vX.Y.Z`).
3. **Palco**: anteprima del widget reale dentro un pozzetto `--inset` con griglia di punti 24px, tacche d'angolo 10px e targhetta mono (`ANTEPRIMA · TUTTO · 360×170`). Il widget è l'unico oggetto "lucido" del palco: il resto è opaco.
4. **Canali, non card**: elenco widget come righe da 56px separate da hairline (LED colore metrica, nome, layout + n elementi, mini-sparkline reale, switch, `Modifica`), riga selezionata con barra accento 2px.
5. **Letture divise da hairline**: striscia KPI unica (4 celle, divisori 1px, niente tile/icone in cerchio): etichetta 12px, valore mono 28px, secondario 12px, sparkline 72×28.

**Materiali e vetro (regola dura).** Guscio e pannelli del Hub sono **opachi** (`--bg-*`); il "Mica" nativo Tauri è un bonus con fallback solido `#101113`, non un `backdrop-filter` su tutta la finestra. Il vetro (Acrylic/Mica del widget, blur) vive **solo** sui widget e sulle superfici transitorie (popover, menu, tooltip); mai su rail, pannelli o card del Hub. Se Trasparenza di Windows è disattivata, i widget passano a `Pannello pieno` e il Hub a tinta solida. Niente glow decorativi: ombra = contatto; alone solo su LED live e focus.

**Cosa arriva dalla ricerca `ui-ux-pro-max`.** Query: `"desktop system monitor dashboard dark glass" --design-system -p "HWWidget Hub" --density 8 --variance 6 --motion 4`. Esito: pattern *Real-Time / Operations Landing*, stile *Glassmorphism*, palette slate `#0F172A/#1B2336` + verde `#22C55E`, font Plus Jakarta Sans, effetti blur 10–20px + bordo bianco 20%. **Adottato**: "dark tech + status green" → verde/ambra/rosso solo semantici; telemetria onesta → timestamp, stato stale, pausa, snapshot statico con motion ridotto; densità 8 → spaziature 4–24px. **Scartato e perché**: palette slate e CTA verde (tradiscono il DNA grafite/blu `#4CC2FF` dei widget); Plus Jakarta Sans (font remoto, vietato: solo font di sistema); blur sul guscio (contro Fluent e costo GPU); stagger delle card in ingresso (rumore in un'app quotidiana).

**Da `windows-fluent-design` (con deviazioni dichiarate).** Adottati: rampa Segoe UI Variable, pesi solo 400/600, sentence case, griglia 4px, Segoe Fluent Icons (non MDL2) a 16/20/24, Mica/Acrylic con fallback, motion 167/250/333ms, anello di focus, target ≥32px, High Contrast. Deviazioni: rotaia custom 80px invece di NavigationView; raggi 6px su controlli e 10px su pannelli (invece di 4/8) per una sensazione "strumento"; fascia telemetria custom nel titlebar. **Da `design-engineering`**: superfici scure a gradini (non `#000`), testo bianco 92–95% mai puro, divisori solidi, ombre che sussurrano (o solo hairline), niente "dashboard tell" (icona in cerchio, numero 48px, tile colorate), niente animazione sui tick dei dati, microcopy specifico, tell AI da evitare.

---

## 2. Design token

### 2.1 Colori — tema scuro (predefinito) e chiaro

| Token | Scuro | Chiaro | Uso |
|---|---|---|---|
| `--bg-0` | `#101113` | `#E9EBEF` | guscio finestra, fallback Mica |
| `--bg-1` | `#15171A` | `#F2F3F6` | topbar, rotaia |
| `--bg-2` | `#1A1D21` | `#FAFBFC` | superficie pagina e pannelli |
| `--bg-3` | `#21252A` | `#FFFFFF` | card, popover, controlli elevati |
| `--bg-4` | `#2A2F35` | `#F5F6F8` | hover su superfici |
| `--inset` | `#0C0D0F` | `#EEF0F3` | pozzetto palco, input, tracce |
| `--stroke-1` | `#262A30` | `#DADDE2` | divisori e hairline |
| `--stroke-2` | `#30353C` | `#C9CDD3` | bordi controlli |
| `--stroke-3` | `#3D444D` | `#B4B9C1` | hover, bordi forti |
| `--text-1` | `#F2F3F5` | `#14171A` | testo primario |
| `--text-2` | `#ABB0B8` | `#4E545C` | testo secondario |
| `--text-3` | `#8A9099` | `#636973` | terziario/helper (≥4.5:1) |
| `--text-dis` | `#6B717A` | `#8E949C` | disabilitato |
| `--accent` | `#4CC2FF` | `#4CC2FF` | fill accento, selezione, live |
| `--accent-hover` | `#6FD0FF` | `#6FD0FF` | hover accento |
| `--accent-pressed` | `#35AAE9` | `#35AAE9` | pressed accento |
| `--on-accent` | `#04283A` | `#04283A` | inchiostro su accento |
| `--accent-text` | `#6FD0FF` | `#0A5FBF`* | link, icone attive (≥4.5:1) |
| `--accent-soft` | `color-mix(in srgb, var(--accent) 14%, transparent)` | `color-mix(in srgb, var(--accent) 10%, transparent)` | fondo voce attiva/soft (segue l'accento) |
| `--focus` | `#6FD0FF` | `var(--accent-text)` | anello di focus 2px, offset 2 |
| `--ok` | `#5CD66E` | `#147A36` | successo |
| `--warn` | `#FFC107` | `#8A6100` | attenzione |
| `--danger` | `#FF6B6B` | `#C42B2B` | errore/distruttivo |
| `--scrim` | `rgba(8,9,11,.62)` | `rgba(16,18,22,.42)` | dietro modali |

\* In tema chiaro `--accent-text` (e quindi `--focus`) è `#0A5FBF` per il Blu predefinito; per gli altri accenti si ricava con `color-mix(in oklch, var(--accent), #000 30%)` (minimo verificato ≥4.5:1 su bianco). Il **fill** resta il colore swatch con inchiostro `#04283A` (tutti gli 8 swatch verificati: minimo 5.04:1 su Rosso). L'accento è configurabile in Aspetto tra gli 8 swatch del widget; default Blu `#4CC2FF`. Non colora i dati: i colori delle metriche sono indipendenti.

**Contrasti verificati (scuro, su `--bg-2` → `--bg-3`)**: primario 15.2→13.9; secondario 7.8→7.1; terziario 5.3→4.8; accento 8.4→7.7; ok 9.1→8.3; warn 10.4→9.5; danger 6.1→5.6; inchiostro su accento 7.6. Chiaro: primario 17.4, secondario 7.4, terziario 5.3, accento-testo 6.0, ok 5.2, warn 5.4, danger 5.4. Non usare testo <4.5:1; il testo disabilitato è escluso ma resta ≥3:1 quando possibile.

### 2.2 Colori delle metriche (fedeltà widget, invariati)

| Metrica | Scuro | Chiaro | Note |
|---|---|---|---|
| CPU | `#A78BFA` | `#6B4AE8` | uso; frequenza = colore RAM |
| GPU | `#FFB84D` | `#D17A00` | uso; VRAM `#8FA6C6` / `#5B7294`; watt `#FF8A65` / `#E05A1E` |
| RAM | `#4FD1C5` | `#008F86` | uso; velocità = colore NetDown |
| Rete | down `#4CC2FF` / up `#6CCB5F` | `#0A84FF` / `#28A745` | due serie nei grafici |
| Disco | lettura `#4CC2FF` / scrittura `#FF8A65` | `#0A84FF` / `#E05A1E` | due serie |
| DeepSeek | `#4D6BFE` saldo, `#30C47A` speso/ok, `#A855F7` | `#3B55D9`, `#1B8A53`, `#7E3BD1` | grafico giornaliero a barre |
| AI provider | DeepSeek `--ok`, ChatGPT colore Rete down, Claude colore Watt | idem | solo numeri |
| Automatico | uso ≥85 `--danger`, ≥60 `--warn`, altrimenti `--ok`; temp ≥80 `--danger`, ≥60 `--warn`, altrimenti `--ok` | idem | vale per barre/valori dei pannelli; i grafici "auto" usano il colore predefinito della metrica |

Swatch selezionabili (Colori metriche): Blu `#4CC2FF`, Verde `#5CD66E`, Ambra `#FFB84D`, Rosso `#FF5B5B`, Viola `#A78BFA`, Turchese `#4FD1C5`, Rosa `#FF7AC6`, Grigio `#B0B6BF` + `Automatico` + hex custom `#RRGGBB`.

### 2.3 Tipografia

Famiglie locali, nessun webfont: **UI** `"Segoe UI Variable Text", "Segoe UI Variable Display", "Segoe UI", system-ui, sans-serif`; **Display** (titoli ≥20px) `"Segoe UI Variable Display", "Segoe UI", sans-serif`; **Mono** (valori live, hex, timestamp, assi) `"Cascadia Mono", Consolas, monospace` con `font-variant-numeric: tabular-nums`. Pesi solo 400 e 600. Sentence case ovunque; uppercase solo per targhette mono corte (max 1–2 per schermata, tracking .06em).

| Ruolo | Font / peso | Size / line | Uso |
|---|---|---|---|
| Titolo pagina | Display 600 | 28 / 36 | `Plancia`, `Widget “TUTTO”` |
| Titolo sezione | Display 600 | 18 / 24 | header pannelli, modale |
| Titolo card | UI 600 | 14 / 20 | nomi widget, voci catalogo |
| Corpo | UI 400 | 14 / 20 | descrizioni, helper |
| Controllo/etichetta | UI 600 | 13 / 18 | bottoni, segmented, label |
| Dato secondario | UI 400 | 12 / 16 | meta, chip, caption |
| Valore live | Mono 600 | 28–32 / 32 | letture Plancia |
| Valore tabellare | Mono 400/600 | 12–13 / 18 | righe canali, timestamp, hex |
| Targhetta mono | Mono 600 | 12 / 16 | `ANTEPRIMA · 360×170`, eyebrow (tracking .06em) |

Minimo 12px; massimo 6 taglie per schermata; i numeri live non cambiano larghezza (tabular nums, decimali fissi, unità sulla stessa riga).

### 2.4 Spaziatura, layout, raggi, ombre

- **Spaziatura (base 4)**: `4, 8, 12, 16, 20, 24, 32, 40, 48`. Padding pagina 24 (≥1040) / 16 (<1040); padding pannello 16; padding celle letture 16; gap griglia 12 (16 tra blocchi); gap tra controlli adiacenti ≥8.
- **Shell**: topbar 40; rotaia 80 (≥1040) / 64 (<1040); default 1120×760; minimo 900×620; contenuto max 1320.
- **Raggi**: `--r-xs: 4` (badge, item menu, celle); `--r-sm: 6` (bottoni, input, segmented, chip); `--r-md: 8` (popover, menu, dropdown); `--r-lg: 10` (pannelli, card, tile); `--r-xl: 12` (palco, modali, finestra widget); `--r-pill: 999` (switch, slider, LED).
- **Ombre** (solo su superfici elevate, mai glow): `--shadow-1: 0 1px 2px rgba(0,0,0,.35), 0 0 0 1px var(--stroke-1)`; `--shadow-2: 0 8px 24px rgba(0,0,0,.40), 0 0 0 1px var(--stroke-2)`; `--shadow-3: 0 24px 64px rgba(0,0,0,.55), 0 0 0 1px var(--stroke-2)`. Chiaro: alpha .08/.12/.16 con base `#111`. In scuro l'elevazione è prima di tutto il gradino di superficie (`bg-2 → bg-3 → bg-4`) + hairline; `inset 0 1px 0 rgba(255,255,255,.05)` solo su palco e card del catalogo.
- **Motion (token)**: `--dur-1: 100ms` (press), `--dur-2: 160ms` (hover/popover/list), `--dur-3: 200ms` (pagina/modale), `--dur-4: 240ms` (palco/layout); `--ease-out: cubic-bezier(0.25,1,0.5,1)` (hover, popover); `--ease-enter: cubic-bezier(0.23,1,0.32,1)` (ingressi, modali, toast); `--ease-move: cubic-bezier(0.22,1,0.36,1)` (thumb segmented, indicatori A→B); `--ease-press: cubic-bezier(0.2,0.8,0.2,1)`. Exit = 60–80% dell'enter, solo opacity. Rispetta `prefers-reduced-motion` e l'impostazione app "Riduci animazioni": niente traslazioni/scale, solo fade ≤83ms; i dati continuano ad aggiornarsi.

---

## 3. Architettura dell'informazione e layout

### 3.1 Shell e navigazione

```
┌──────────────────────────────────────────────────────────────────┐
│ HW · Plancia   CPU 18%  GPU 20%  RAM 22%  ● Live 1s   – □ ×      │  ← topbar 40px (titlebar Tauri)
├──────┬────────────────────────────────────────────────────────────┤
│ rail │  pagina — header + contenuto (padding 24 / 16)             │
│ 80px │  fascia telemetria 40 · rotaia 80 (64 se < 1040)           │
│      │  palco sticky · inspector a destra                         │
└──────┴────────────────────────────────────────────────────────────┘
```

Rotta hash, stato nell'URL (deep link + back/forward): `#/plancia`, `#/widget/<id>`, `#/aggiungi`, `#/aspetto`, `#/ai/<provider>`, `#/impostazioni`. La rotaia ha 6 destinazioni (tabella sotto), `aria-current="page"`, frecce Su/Giù quando il focus è nella rotaia, `Ctrl+1…6`; `Widget` apre l'ultimo widget selezionato (altrimenti `Aggiungi`). La rotaia non si espande: a 900px mostra solo icone 24px con tooltip e `aria-label`; l'etichetta 11px resta sotto l'icona quando c'è spazio. In fondo: LED motore + versione (non cliccabile; tooltip con stato e uptime).

| # | Destinazione | Rotta | Cosa contiene | Azione primaria |
|---|---|---|---|---|
| 1 | **Plancia** (Overview) | `#/plancia` | letture live, palco widget selezionato, canali, stato provider AI | `+ Nuovo widget` |
| 2 | **Widget** | `#/widget/<id>` | palco + inspector proprietà del widget | `Porta in primo piano` |
| 3 | **Aggiungi widget** | `#/aggiungi` | catalogo dei moduli con miniature vive, filtri | `Crea` per modulo |
| 4 | **Aspetto** | `#/aspetto` | tema, accento, materiali, scala testo, animazioni + campione vivo | `Ripristina aspetto` |
| 5 | **AI & provider** | `#/ai/<provider>` | stato provider, chiavi, verifica, budget, privacy | `Verifica e salva` |
| 6 | **Impostazioni app** | `#/impostazioni` | lingua, intervalli, aggiornamenti, avvio, manutenzione, info | — |

### 3.2 Griglia e breakpoint

- **≥1040px (1120×760)**: rotaia 80; 12 colonne, gap 12; padding 24; contenuto 992px a 1120.
- **900–1039px (900×620)**: rotaia 64 icon-only; 12 colonne, gap 12; padding 16; contenuto 804px a 900. Le pagine si riorganizzano (sotto), non si scalano.
- **Oltre 1320**: il contenuto si centra (max 1320); sotto 900 non supportato (la finestra si blocca a 900×620).
- La pagina scorre verticalmente; topbar e rotaia restano fisse. Il palco del widget resta sticky e l'inspector scorre internamente. Il tick 1 Hz del Hub si ferma quando la finestra è nascosta/minimizzata e si riallinea al ritorno.

### 3.3 Plancia (Overview)

**1120×760** — header (titolo 28 + sottotitolo 1 riga; a destra `+ Nuovo widget` primario) → **striscia letture** (4 celle: CPU, GPU, RAM, Rete; altezza 88, un solo pannello con divisori verticali 1px; valore 28 mono + secondario 12 + sparkline 72×28 a destra) → **griglia principale** (480px): **Palco** (7 col) | colonna destra (5 col) con **Canali** (in alto, flex) e **Provider AI** (in basso, 3 righe). La pausa delle letture sta nella fascia di telemetria (`Live · 1 s` → `In pausa`).
- **Palco** (7 col): header 44px con nome widget (14 semibold) + chip layout + `Adatta` (ghost, fit); pozzetto con griglia punti, tacche d'angolo e targhetta mono; widget renderizzato 1:1 a `config.width` (default 360) centrato; se l'altezza naturale supera il pozzetto → scroll interno con maschera in basso e `Adatta` (scala fit con percentuale in targhetta). Sotto: riga 40px con `Elementi: 5 · Tema: Come Windows · Materiale: Acrylic sfocato` e link `Apri e modifica →`. Se nessun widget: empty state nel palco (`Nessun widget attivo`, body, `Crea un widget` primario + `Riapri widget chiusi` ghost).
- **Canali** (5 col): header con titolo 14 + contatore (`3 widget · 2 visibili`) + `Gestisci` ghost; righe 56px: LED 6px colore metrica primaria (o accento se AI/DS), nome 14 semibold, meta 12 (`Pannello + grafici · 5 elementi`), sparkline 72×24 (dati reali), chip `In primo piano` se topmost, switch visibilità 40×22 (target riga intera), icona `Modifica` 32×32. Click riga = seleziona (crossfade palco 140ms); doppio clic o `Modifica` = pagina widget. Nascosti: riga a 64% + chip `Nascosto`. Lista scrollabile; oltre 6 righe scroll interno.
- **Provider AI** (5 col): 3 righe da 36px (LED + nome + stato breve: `Attivo · 14:32`, `Non configurato`, `Errore`), footer `Configura provider →` (→ `#/ai/deepseek`).
- **900×620**: letture 2×2 (celle 72px, divisori incrociati); griglia principale a colonna singola: Palco full-width (pozzetto 320px) → Canali full-width → Provider AI in 3 celle orizzontali; la pagina scorre.

### 3.4 Pagina Widget (editor a 3 zone)

Header: breadcrumb `Widget / TUTTO` (12 terziario), titolo modificabile inline (input senza cornice, 28 Display 600; placeholder = nome dedotto; Invio/blur salva), chip stato (`In primo piano` / `Visibile`), a destra `Porta in primo piano` (primario) e `Adatta altezza` (secondario). Sotto: **Palco** (flex, 656px a 1120 / 508px a 900) | **Inspector** 320px (280px a 900), gap 16.

- **Palco**: in alto la **striscia dei 5 layout** (tasti da 64×56: pittogramma 28×20 + etichetta 12; attivo = fondo `--accent-soft`, bordo accento, testo primario): Righe / Card / Tessere / Pannello / Pannello + grafici; a destra un segmented compatto `Tema` (Come Windows · Scuro · Chiaro) e toggle `Adatta` (fit) / `100%`. Il cambio layout/scala/colore aggiorna il widget in place (crossfade 140ms, nessun ricaricamento pagina); il pozzetto è identico alla Plancia ma più alto (min 300); targhetta mono aggiornata (`ANTEPRIMA · CARD · 360×170`).
- **Inspector** (pannello `--bg-2`, bordo `--stroke-1`, radius 10; header sticky `Proprietà` + `Salvato ✓` mono 12): sezioni accordion a hairline (non card), stato aperto ricordato per widget; **aperte di default: Composizione, Elementi**.
  1. **Composizione**: Nome (input), Tema (segmented 3), Materiale (select 5 voci: Acrylic sfocato, Mica, Mica Alt, Acrylic DWM, Pannello pieno — helper sotto), Opacità pannello (slider 0–100%, default 45%).
  2. **Elementi visibili**: due gruppi `Visibili (n)` e `Nascosti (n)`; riga 40px con grip 32, icona 16, nome, switch 40×22; drag nel gruppo visibile con linea d'inserzione 2px accento e FLIP 160ms; tastiera: Space prende, ↑/↓ sposta, Space rilascia, Esc annulla; `Alt+↑/↓` scorciatoia; toggle sposta tra i gruppi; `Ripristina ordine` ghost. Ordine persistito in `Order`, default: pannelli `cpu,gpu,ram,disk,net,ai,ds`, righe `net,cpu,gpu,ram,disk,ai,ds`.
  3. **Colori delle metriche**: 6 righe (CPU, GPU, RAM, Disco, Rete, DeepSeek): bottone swatch 32 + hex mono 12 + `Automatico`; apre popover palette (8 swatch 32×32 in griglia 4×2, `Automatico`, campo hex custom, reset). Nota auto: "verde/ambra/rosso in base al valore" (barre/valori) o "colore predefinito" (Rete/DeepSeek).
  4. **Grafici**: Stile (segmented 4: Area · Linea · Barre · Scalini), Durata (select: 30 s, 1 min, 3 min, 5 min, 10 min), Aggiornamento (select 0,5 · 1 · 2 s), Larghezza grafici (slider 0.3–4), Altezza grafici (slider 0.4–3).
  5. **Dimensioni e scala**: Larghezza × Altezza (input numerici 140–4000 / 70–2000, step 10) + `Adatta altezza`; Scala generale (0.5–2.5), Dimensione testo (0.6–2.2), Altezza elementi (0.6–3).
  6. **Comportamento**: switch `Sempre in primo piano`, `Tieni sul desktop`, `Blocca posizione`, `HUD: clic attraverso` (helper `Ctrl+Alt+H per uscire`), `Rendering CPU` (helper overlay FPS NVIDIA); Monitor (select/segmenti con nome schermo + principale).
  7. Footer: `Chiudi widget` ghost-danger (helper: configurazione salvata, riapribile da Impostazioni → Manutenzione) e `Duplica` secondario.
- **900×620**: inspector 280px ancora affiancato (non drawer); header e striscia layout si compattano (i 5 tasti layout vanno a capo sotto il tema se il palco è <600px); il palco resta sticky, l'inspector scorre. Sotto 860px (non supportato) l'inspector diventerebbe drawer.

### 3.5 Aggiungi widget

Header + filtro segmented (`Tutti` · `Combinati` · `Sensori` · `AI`) + contatore. Griglia 3 colonne a 1120 (2 a 900), gap 16. Card modulo (min 190px, `--bg-2`, radius 10, bordo `--stroke-1`; hover `--bg-3` + stroke-2, 140ms): **miniatura viva** in alto (pozzetto 100%×120, render reale del widget alla scala 0.55 con i dati correnti; se un dato manca mostra `n/d`, mai numeri finti), titolo 16 semibold, descrizione 13 secondaria (2 righe max), footer con chip mono layout + `Crea` (secondario; `TUTTO` primario come consigliato). Click `Crea` → crea il widget, toast `Widget “CPU” creato` con azione `Apri`; la card mostra `✓ Creato` per 1,2s (nessun blocco). Catalogo (8 preset invariati): **Combinati** TUTTO (Righe), CPU+GPU (Card); **Sensori** CPU, GPU, RAM (Tessere), RETE (Righe); **AI** AI (Pannello + grafici, solo numeri), DEEPSEEK (Pannello + grafici). Vuoto (filtro senza risultati): empty state con `Mostra tutti`. Limite widget raggiunto: `Crea` disabilitato + helper `Limite widget raggiunto`.

### 3.6 Aspetto

Griglia **7 col controlli | 5 col campione sticky** (a 900: `minmax(380px,1fr) 300px`, resta a 2 colonne). Controlli in pannello unico con righe `impostazione` (label 14 + helper 12 a sinistra, controllo a destra, divisori hairline; nessuna card per riga):
- **Tema**: Sistema · Scuro · Chiaro (segmented);
- **Accento**: 8 swatch 32×32 + `Predefinito` (Blu) — aggiorna `--accent` e derivati;
- **Materiale finestra**: Mica · Solido (Mica disabilitato con helper se non disponibile; fallback automatico);
- **Widget — materiale predefinito**: Acrylic sfocato · Mica · Mica Alt · Acrylic DWM · Pannello pieno (per i nuovi widget); **Opacità pannello predefinita**: slider 30–80% (default 45%);
- **Dimensione testo interfaccia**: 90 · 100 · 110 · 125% (scala il root font-size; target minimi invariati);
- **Animazioni**: Segui Windows · Riduci (segmented);
- Footer `Ripristina aspetto` ghost (conferma modale). Autosalvataggio; `Salvato ✓` nell'header.

**Campione** (sticky, `--bg-2`, radius 10): pozzetto con griglia punti che mostra il widget TUTTO reale con tema/materiale/scala correnti + sotto una riga di controlli campione (bottone primario, secondario, switch, slider, campo, segmenti) per verificare accento e stati in tempo reale; targhetta mono `CAMPIONE · TUTTO · 1:1`. Ogni modifica si riflette entro 140ms.

### 3.7 AI & provider

Header + **striscia stato** (un pannello, 3 celle: DeepSeek / ChatGPT / Anthropic; LED + stato `Attivo · ultima lettura 14:32` / `Non configurato` / `Token non valido`). Sotto: **7 col pannello provider** | **5 col colonna stato** (a 900: colonna singola, pannelli destra sotto in 2 colonne). Segmented provider in cima al pannello (DeepSeek · OpenAI · Anthropic; `#/ai/<provider>`).
- **DeepSeek**: `Chiave API DeepSeek` (password + occhio, stato `Salvata`/`Non salvata`, helper "Lascia vuoto per mantenere la chiave salvata"); `Token di utilizzo DeepSeek` (password + occhio, helper); callout warn `--warn` con icona: "credenziale di sessione del tuo account: non condividerla… cifrata con DPAPI, puoi cancellarla"; azioni `Verifica e salva` (primario) + `Salva` (secondario) + `Apri platform.deepseek.com ↗` (ghost, URL fisso, browser di sistema); accordion `Come ottenerlo` con 3 passi numerati e l'espressione Console in Cascadia Mono con `Copia` (copia solo l'espressione, mai un segreto); campo `Budget mensile (opzionale)` (0 = non impostato). Errori inline sotto il campo + focus sul primo invalido; verifica: spinner inline 14px + `Verifica in corso…`, poi esito inline (ok/warn/danger) e toast.
- **OpenAI / Anthropic**: `Chiave amministratore` (password), helper su permessi fatturazione/amministratore, `Verifica e salva`, `Budget mensile`, nota "spesa del mese e della settimana"; niente campi token.
- **Colonna destra**: `Stato lettura` (ultima lettura, prossimo aggiornamento, `Aggiorna ora`; l'intervallo si imposta in Impostazioni app → Generale), `Privacy e sicurezza` (chiavi cifrate DPAPI legate all'account Windows; file segreti in mono con `Apri cartella`; callout: nessun backup, se il profilo cambia reinserire; `Cancella tutte le chiavi` danger → modale di conferma con conteggio), `Come funziona` (3 righe: chiavi locali → chiamate dirette ai provider → nessuna telemetria).
- Stato vuoto (nessuna chiave): strip mostra `Nessun provider configurato`, callout informativo con i 3 passi e focus sul campo DeepSeek.

### 3.8 Impostazioni app

Colonna singola max 720px, con **indice sezioni sticky** 176px a sinistra (≥1040; nascosto sotto 1040) e scroll-spy. Righe `impostazione` a hairline (label 14 + helper 12 a sinistra, controllo a destra; nessuna card):
- **Generale**: Lingua (select); `Aggiornamento dati`: intervallo lettura AI (5/15/60/180 min).
- **Aggiornamenti**: `Controlla aggiornamenti all'avvio` (switch); stato canale inline (`Canale non configurato: aggiornamenti automatici disattivati in questa build` con chip warn, oppure data ultimo controllo) + `Controlla ora`.
- **Avvio e accesso**: `Avvia con Windows` (switch); `Hub dal tray` (valore `Attivo`, informativo); `Scorciatoia HUD` (valore mono, es. `Ctrl+Alt+H`, o `non disponibile`).
- **Manutenzione**: `Chiudi tutti i widget` (secondario; i widget restano salvati); `Widget chiusi (n)` lista righe con nome + `Riapri` (sezione visibile solo se n>0); `Esci da HWWidget` (ghost-danger con conferma modale).
- **Informazioni**: `Cartella dati` (percorso mono selezionabile + `Copia` + `Apri cartella`); `Versione` (mono); nota `Separazione dalla vecchia HWWidget` (dati in `%LOCALAPPDATA%\HWWidgetRs`, nessuna lettura della vecchia installazione).
- **AI & provider** non è più qui: riga di rimando `Gestisci chiavi e provider in AI & provider →` (evita duplicazione). Autosalvataggio con `Salvato ✓`; errori inline; azioni distruttive solo con conferma.

---

## 4. Componenti, stati, accessibilità

| Componente | Misura / stile | Stati (hover · focus · active · disabled) | Note |
|---|---|---|---|
| Bottone primario | h32, pad 12, r6, accento + `--on-accent`, 13/600 | hover `--accent-hover` · focus ring 2px offset 2 · pressed `--accent-pressed` + scale .98 100ms · disabled `--bg-3`/`--text-dis` | Mai gradiente; una sola azione primaria per area |
| Bottone secondario / ghost | h32, r6; secondario `--bg-3` + stroke-2; ghost trasparente | hover `--bg-4` / `--bg-3` · focus ring · pressed scale .98 · disabled opacity .45 + no pointer | Ghost per toolbar e icone con testo |
| Bottone danger | h32, r6, trasparente, testo `--danger`, bordo `--stroke-3` | hover `rgba(255,107,107,.12)` + bordo danger · focus ring · pressed .18 · disabled | Distruttivo solo in modale di conferma |
| Icon button | 32×32 (40×40 nel palco se serve), r6, icona 16 | hover `--bg-4` · focus ring · pressed · disabled | `aria-label` + tooltip (delay 500ms, fade 120ms) |
| Segmented | h32, contenitore `--inset` r6 pad 2, thumb `--bg-3` r4 | thumb 220ms `--ease-move`; hover testo primario; focus ring; disabled | `role=radiogroup`, frecce, roving tabindex, `aria-checked` |
| Switch | track 40×22 r11, knob 14, off `--stroke-3`/`#8A9099`, on `--accent`/`#04283A` | knob 180ms `--ease-out`; hover track schiarito; focus ring; disabled | `role=switch`; tutta la riga cliccabile (target ≥32) |
| Slider | track 4 r2, fill accento, thumb 16 visivo in area 32 | hover thumb 18; focus ring; drag/frecce; disabled track | `aria-valuetext`; valore mono a destra; step 0.05/0.1 |
| Campo testo / password | h32, r6, `--inset`, stroke-2, pad 10, 14px | hover stroke-3 · focus bordo accento + anello 3px soft · errore bordo danger + helper 12 + focus sul primo errore · disabled | Label sempre visibile sopra/sinistra, mai solo placeholder; occhio 32×32 |
| Select / dropdown | trigger h32 r6; popover r8 `--bg-3`, shadow-2, pad 4; item h32 r4 | item hover `--bg-4`; selezionato soft + check; 160ms enter / 100ms exit; Esc/outside chiude e riporta focus | `role=listbox/option`, type-ahead, max-height 320 |
| Palette colori | popover r8, 8 swatch 32×32 (cerchio 22 + anello), `Automatico` riga 32, hex input | swatch hover scala 1.06; selezionato anello accento 2px + check; focus ring | Nome colore + hex in `aria-label` e `title`; non solo colore: check |
| List editor elementi | riga 40, grip 32, switch 40×22 | hover `--bg-3`; dragging: riga elevata + linea inserzione 2px; focus ring; disabled | Space/↑↓/Esc; `aria-live`: "CPU spostato in posizione 2 di 5"; niente drag-only |
| Toast | max 360, r8, `--bg-3`, shadow-2, pad 12/14, icona 16 + testo 13 + azione | enter 200ms translateY(8→0)+fade; exit 120ms; auto-dismiss 4s (errore 6s); pausa su hover/focus; max 3 in stack | bottom-right 16px; `role=status` (polite) / `alert` per errori; non copre i controlli finestra |
| Modale | 440–480, r12, `--bg-2`, shadow-3, pad 20; scrim `--scrim` | enter 200ms scale .97→1 + fade; exit 120ms fade; focus trap; Esc; focus iniziale su Annulla; focus restituito | Titolo 18/600, body 14, azioni a destra; solo per conferme distruttive o scorciatoie |
| Tooltip | `--bg-3`, r6, stroke-2, 12/16, pad 6/8, max 260 | delay 500ms, fade 120ms; nessun contenuto interattivo | `aria-describedby`; non per informazioni essenziali |
| Chip / LED stato | h22, r4, 12/16, pallino 6px + testo; soft bg 12% | — | Sempre pallino + testo (mai solo colore); `ok/warn/danger/info/neutro` |
| Empty state | centrato nel pannello, icona 24 terziaria, titolo 16/600, body 13/20 max 44ch, 1 azione primaria | — | Niente illustrazioni decorative; copy specifico ("Nessun widget attivo", non "Oops!") |
| Skeleton / verifica | shimmer solo per caricamenti >150ms; verifica AI: spinner 14 + testo | shimmer disattivato con motion ridotto | Niente spinner senza stato su operazioni lunghe: mostra "Verifica in corso…" |

**Accessibilità trasversale.** Tutti i target ≥32×32 (riga switch/checkbox cliccabile per intero; 44×44 solo se touch). Focus visibile ovunque: `outline: 2px solid var(--focus); outline-offset: 2px` (`--focus` = `#6FD0FF` scuro / `--accent-text` chiaro), mai `outline: none` senza sostituto. Landmark: `<header>` topbar, `<nav aria-label="Sezioni">` rotaia, `<main>`; `aria-current="page"`. Tastiera: `Tab/Shift+Tab`, `Ctrl+1…6` pagine, `Ctrl+N` aggiungi, `Ctrl+P` pausa letture, `?` scorciatoie, `Esc` chiude popover/modale, frecce in segmented/select/rotaia/lista. Contrasto: testo ≥4.5:1, grafica e bordi interattivi ≥3:1, verificato con checker (non a occhio). Non affidarsi al solo colore: LED + testo, grafici + valori, alert con icona. Grafici: nel widget reale `role="img"` + `aria-label` con metrica, valore e finestra ("CPU, utilizzo 18%, ultimi 60 secondi"); l'anteprima del Hub è `aria-hidden="true"` con un riassunto `sr-only` ("Anteprima del widget TUTTO: CPU 18%, GPU 20%…") per non annidare controlli. `prefers-reduced-motion`, `prefers-contrast: more` / `forced-colors` (Canvas/CanvasText/Highlight), trasparenza disattivata e testo ingrandito 125% devono restare leggibili.

---

## 5. Fedeltà ai widget: specifiche dei 5 layout

I widget **non cambiano estetica**: stesse palette, proporzioni, tipografia, grafici. Nel nuovo stack il renderer del widget è un componente locale condiviso tra finestra widget, palco, campione Aspetto e miniature di Aggiungi (unica fonte: stessi token e stesse costanti). Nessun blur/glass aggiunto dentro il widget oltre al materiale del pannello.

**Contenitore e scala.** Finestra senza decorazioni, radius 12, bordo 1px `PanelBorder` (`rgba(255,255,255,.14)` scuro / `rgba(0,0,0,.12)` chiaro), padding 12×10; sfondo `Panel` (`#181818` / `#FAFAFA`) con materiale e `PanelOpacity` (default 0.45, range 0–1); default 360×170, minimo 140×70. Fattori: `ts = TextScale × UiScale × fit`, `rs = RowScale × UiScale × fit`, `u = clamp(width/211, 0.62, 2.4) × TextScale × UiScale × fit`; `fit` = fattore di adattamento altezza. Font: Segoe UI Variable Text / Segoe UI; mono Cascadia Mono / Consolas; icone: stessi pittogrammi, mappati sui **glifi equivalenti di Segoe Fluent Icons** (verificare i code point; fallback SVG locale se un glifo manca). Titolo `HW Widget` (icona 13 + testo 13 semibold) solo se `ShowTitle`. Non aggiungere hover chrome: restano solo i trigger informativi (ⓘ) e il refresh DeepSeek; in HUD click-through il widget non riceve eventi.

| Layout | Struttura e spaziature | Tipografia / valori | Grafico | Note |
|---|---|---|---|---|
| **Righe compatte** (`Rows`) | Nessuna card: righe impilate min 30×rs; griglia `[label auto][valore 1fr][grafico 1fr×GraphWidthScale]` | label 10.5×ts semibold `TextDim`; valore 12.5×ts mono `Text`; riga = rete `↓ down  ↑ up`, disco `L read · S write`, altri `main · sub` | h = max(8, 30rs−4)×GraphHeightScale, margin-left 8; due serie per rete/disco; auto-scala per rete/disco | AI = blocco righe; DeepSeek = riga `DEEPSEEK` 10.5 + valore 12.5 mono (`Saldo … · Speso …`), senza grafico |
| **Card per elemento** (`Cards`) | Card per metrica radius 10, `Card` bg, pad 12×8×12×10, margine sotto 6; righe min 34×rs | titolo 17×ts semibold `TextDim` allineato a destra; valore 20×ts mono, larghezza min 96×ts | h = 26×rs×GraphHeightScale, margin-left 10; righe con grafico: rete 1ª/2ª, CPU 1ª/2ª, GPU 1ª/2ª/3ª, RAM 1ª, disco 1ª/2ª; auto-scala su rete, disco, CPU freq, GPU watt | Conteggi righe: rete 3 (down/up/link), CPU 2 (uso/freq), GPU 3 (uso/VRAM/watt), RAM 2 (uso/velocità), disco 2 (L/S); AI e DeepSeek hanno card dedicate (DeepSeek: Saldo/Speso 17×ts mono semibold) |
| **Tessere** (`Tiles`) | Metriche in griglia 2 colonne (1 se una sola metrica), margine −4; tile radius 10, `Card`, pad 10×8×10×10, margine 4 | icona 15×ts; nome 10×ts semibold dim; valore 26×ts semibold mono; sub 10×ts dim | h = 18×ts×GraphHeightScale, margin-top 2; due serie per rete/disco | Barra 3px (track + fill, radius 2, margini 5) tranne Disco; RAM: main = % uso, sub = `usata/totale · velocità`; AI/DeepSeek a tutta larghezza |
| **Pannello (barre)** (`Panel`) | Sezione per elemento, margine sotto 10×rs; header icona 11.5×u + label 11.5×u semibold + trigger ⓘ; card radius 9, pad 12×9×12×4 | label riga 10×u dim; valore 12×u mono semibold colorato; barra 8.5×u×rs (track/fill, radius metà, top 5); gap righe 14×u×rs | Nessun grafico | Coppie (disco/rete): 2 colonne uguali, label 10 centrata, valore 12.5 mono semibold colorato; AI e DeepSeek hanno blocchi dedicati |
| **Pannello + grafici** (`PanelGraph`) | Identico a Pannello | Idem | Grafico per ogni riga: h = 24×u×GraphHeightScale, margine orizzontale `−CardPad` (12×u, bleed a tutta larghezza card), top 6, clearance 3; coppie: h 22×u, bleed verso il bordo esterno della cella; auto-scala 100 tranne temp (auto) | Stesso ordine e stessi dati del Pannello; il grafico non aumenta il padding della card |

**Grafici (`Sparkline`: Area · Linea · Barre · Scalini).** Finestra = `GraphSeconds` (30–600 s) a ritroso dall'ultimo campione; campionamento 0.5/1/2 s. Linea 1.4px, join round, cap flat; base 1px a `y = h−0.5` in `Track`; auto-scala = max finestra × 1.15 (fisso 100 per uso/VRAM, auto per frequenze, rete, disco, temperatura). **Area**: gradiente verticale dall'alto 37% (`0x5E`) → 8% a 75% (`0x14`) → 0%; maschera laterale: 0–7% fade in, 7–20% pieno, 20–80% pieno, 80–93% fade out, 93–100% 0. **Scalini**: segmento orizzontale poi verticale. **Barre**: max 60 barre (max per bucket), larghezza 62% dello slot (cap 28px se una sola), barre doppie: inner 78% diviso 2 con gap min(3, 12% inner), riempimento `0xCC`, raggio min(bw,bh)/2 max 4. Un solo campione → punto 1.6px. Dati mancanti = `n/d`, mai 0 inventato. Aggiornamento a 1 Hz senza animazione del tratto; hover/click: restano i popover di dettaglio esistenti (CPU core, GPU engine, volumi, interfacce). DPI: canvas a `devicePixelRatio`, linee su mezzi pixel per restare nitide. Colori: §2.2; in "auto" i grafici usano il colore predefinito della metrica e le barre/valori dei pannelli usano le soglie 85/60 (uso) e 80/60 (temp).

**Cosa cambiare (poco e motivato).** (1) Unico renderer condiviso Hub/widget; (2) icone unificate su Segoe Fluent Icons (niente MDL2 nel nuovo codice); (3) `Sparkline` in Canvas 2D/SVG con le stesse costanti (linea 1.4, soglie, gradienti, barre 60, auto-scala ×1.15); (4) materiali nativi Tauri con fallback solido identico al WPF quando Acrylic/Mica non è disponibile; (5) formati numerici italiani invariati (virgola decimale, unità `%`, `GB`, `KB/s`, `°C`, `W`, `MT/s`, valute `¥/$/€`). **Cosa non cambiare**: ordine e composizione dei 5 layout, palette, tipografia, densità, geometria dei grafici, testi/etichette, comportamento HUD e click-through.

---

## 6. Micro-interazioni e motion

| Momento | Movimento | Durata / curva |
|---|---|---|
| Hover superfici (card, righe, bottoni) | colore fondo/bordo, nessun movimento | 140ms `--ease-out` |
| Pressione bottone/icona | `scale(.98)`, rilascio `scale(1)` | 100ms `--ease-press` / 160ms |
| Cambio voce rotaia | fondo 140ms + barra accento opacity/scaleY 160ms | `--ease-out` / `--ease-move` |
| Cambio pagina (hash) | contenuto: opacity 0→1 + translateY 6→0; topbar/rotaia fermi | 200ms `--ease-enter`; exit 100ms opacity; scroll in cima |
| Cambio tab/segmento | thumb scorrevole; contenuto: crossfade | thumb 220ms `--ease-move`; contenuto 160ms opacity |
| Cambio layout widget nel palco | widget ricreato in place con crossfade; il pozzetto non salta | 140ms opacity; altezza palco fissa (nessuna animazione di layout) |
| Selezione widget nei canali | palco crossfade + riga selezionata (barra accento) | 140ms / 160ms |
| Switch | knob scorrevole + track color | 180ms `--ease-out` |
| Slider | thumb segue il pointer 1:1; valore aggiornato in mono; nessuna animazione del fill | — |
| Popover / dropdown / palette | opacity + translateY(−4→0) | 160ms enter `--ease-enter`; 100ms exit opacity |
| Modale | scrim fade; pannello opacity + scale .97→1 | 200ms enter `--ease-enter`; 120ms exit opacity |
| Toast | translateY(8→0) + opacity | 200ms enter; 120ms exit; 4s (6s errori) |
| Riordino elementi | FLIP delle righe + linea d'inserzione | 160ms `--ease-out`; linea 100ms |
| Valore live (letture, canali) | solo le cifre cambiate: crossfade 120ms, tabular nums, larghezza riservata | 120ms; nessun layout shift |
| Tick dati dei grafici | ridisegno secco a 1 Hz, nessuna animazione del tratto né "draw-on" | 0ms; primo mount: fade 140ms |
| Stato live → pausa/stale | LED verde→ambra + testo (`In pausa` / `Dati non aggiornati da Ns`), il valore resta | 160ms colore; un solo pulse 600ms all'ingresso in stale, nessun pulse continuo |
| Riduci animazioni | niente translate/scale; solo opacity ≤83ms; grafici statici; nessun pulse; i dati si aggiornano comunque | `prefers-reduced-motion` o impostazione app |

Regole: nessuna animazione su `width/height/top/left` (solo transform/opacity; il fill delle barre usa `scaleX`); exit più corti dell'enter; nessuna animazione su hover se `@media (hover: none)`; nessun suono; nessun confetti/spring su azioni quotidiane; il valore live non deve mai far saltare la riga (unità nella stessa cella, spaziatura tabellare, decimali fissi).

---

## 7. Checklist di verifica visiva e anti-pattern

**Checklist (da spuntare su build reale, non su mockup):**
- [ ] 1120×760 e 900×620: nessuno scroll orizzontale, nessun testo troncato ingiustificatamente, rotaia 80→64 corretta, letture 4→2×2, Plancia impilata a 900, inspector 280px leggibile.
- [ ] Tema scuro **e** chiaro completi (nessun controllo nativo bianco/nero, nessun SVG con fill fisso); cambio accento su tutti gli 8 swatch; contrasti ≥4.5:1 testo e ≥3:1 bordi/focus verificati con checker.
- [ ] Trasparenza Windows disattivata / Mica non disponibile → fallback solido corretto; finestra inattiva; massimizzata (angoli 0 lato OS); 100% e 150% DPI; testo UI 125%.
- [ ] Rail: tutti i 6 tasti raggiungibili da tastiera, `aria-current`, tooltip a 900px; topbar trascinabile, doppio clic massimizza, controlli finestra 46×32 con hover chiusura rosso.
- [ ] Focus visibile su ogni controllo (Tab completo, ordine logico); Esc chiude popover/modale e riporta il focus; lista elementi riordinabile con tastiera; segmented con frecce; nessun target <32px.
- [ ] Plancia: letture live, `Live · 1 s`, pausa (valori congelati + `In pausa`), stale dopo 3 tick persi, ripresa; tick fermo a finestra minimizzata; canali con LED + sparkline reale; seleziona→palco aggiornato; 0 widget → empty state.
- [ ] Widget page: i 5 layout commutano senza ricreare la pagina; anteprima 1:1 leggibile; fit/100%; scroll interno per Pannello+grafici; inspector: ogni modifica persiste dopo riavvio; errori inline su hex/nome/dimensioni; ordine elementi e nascosti coerenti col widget.
- [ ] Fedeltà: affiancare vecchio e nuovo widget per Rows, Cards, Tiles, Panel, PanelGraph — stessi colori, font, spaziature, barre, grafici, formati; campionare i pixel dei colori metrica; verificare Area/Linea/Barre/Scalini, doppia serie rete/disco, auto-scala, 1 campione, dati `n/d`.
- [ ] Aggiungi: 8 preset invariati, miniature reali (nessun dato finto), filtro + vuoto, creazione + toast con `Apri`, limite raggiunto → `Crea` disabilitato con spiegazione.
- [ ] Aspetto: campione aggiornato entro 140ms; materiale/opacità predefiniti applicati ai nuovi widget; reset con conferma; scala testo 125% senza clipping.
- [ ] AI: nessun segreto mostrato in chiaro di default; verifica con esito ok/errore/token scaduto; token DeepSeek uguale alla API key rifiutato; callout warn leggibile; cancellazione con conferma; `Copia` copia solo l'espressione, mai un segreto.
- [ ] Impostazioni: widget chiusi riaprono; `Chiudi tutti` non perde configurazioni; uscita con conferma; stato aggiornamenti onesto ("canale non configurato").
- [ ] Motion ridotto: nessuna traslazione/scale, solo fade ≤83ms; grafici fermi; nessun layout shift sui tick; hover disattivato su touch.
- [ ] Screen reader: landmark, nomi dei controlli, `role=switch`, stato toast, riepilogo del palco, grafici etichettati; High Contrast leggibile.
- [ ] Prestazioni: 1 solo store a 1 Hz condiviso; nessun re-render dell'intera pagina a ogni tick; nessun blur sul guscio; CPU a riposo del Hub trascurabile.

**Anti-pattern da evitare (se compare uno di questi, il design è scivolato):**
- Sidebar larga 220–260 + griglia di card identiche; 4 KPI tile con icona in cerchio colorato, numero 48px, pill `+100%`; pattern "landing page" dentro l'app.
- Vetro/blur su guscio, rail, pannelli o ogni card; gradienti viola/fucsia; glow colorato attorno a card, bottoni o LED; ombra `0 2px 8px`; testo bianco puro su nero puro.
- Più di un accento che compete con i dati; verde/ambra/rosso usati come decorazione; sparkline senza dati reali; numeri inventati o `n/d` mostrato come 0.
- Eyebrow mono in maiuscolo su ogni sezione (max 1–2 per schermata); emoji come icone; Segoe MDL2 Assets; set di icone misto; bottoni con gradiente; "card dentro card dentro card".
- Animare i tick dei dati, il tratto dei grafici a ogni aggiornamento, o `width/height`; fade/scale in ingresso di tutte le card; pulse infinito sul LED live; animazioni >250ms su azioni frequenti.
- Controlli solo hover; focus rimosso; target <32px; etichette solo placeholder; errori solo in toast; testo grigio su grigio <4.5:1; affidarsi al solo colore.
- Anteprima del palco con controlli interattivi annidati; selezionare un canale che apre per errore l'editor; salvataggio manuale nascosto (deve essere autosave + `Salvato ✓`); chiedere conferma per azioni reversibili.
- Copy generico ("Benvenuto!", "Oops!", "Awesome!"): usare verbi specifici ("Crea widget", "Verifica e salva", "Widget creato", "Token non valido o scaduto").

---

*Fine documento. Implementazione: `tokens.css` con i custom property sopra, `data-theme="dark|light"`, `data-accent`, un solo renderer widget condiviso, routing hash. Ogni scostamento va motivato qui prima del codice.*
