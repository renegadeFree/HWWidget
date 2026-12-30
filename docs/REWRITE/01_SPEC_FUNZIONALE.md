# 01 — Specifica funzionale e contratto di riscrittura

**Progetto**: HWWidget Next (HW Widget Next 2.0.0) — riscrittura in **Rust + Tauri** dell'app
C#/WPF `.NET 10` presente in `src/`.
**Oggetto**: contratto funzionale verificabile, ricavato dai sorgenti e dalla documentazione
(`README.md`, `docs/ARCHITETTURA.md`, `docs/SICUREZZA.md`, `docs/PIANO.md`, `docs/VERIFICA.md`)
e confermato dai test in `tests/HWWidgetNext.Tests`.
**Data**: 2026-12-30.
**Ambito**: comportamento, dati, protocolli, vincoli di sicurezza e criteri di accettazione.
Non è un documento di stile grafico pixel-perfect, ma contiene tutte le costanti necessarie
per riprodurre l'aspetto e i testi (palette, font, formati, soglie, etichette).

## 0. Convenzioni e regole di fedeltà

- **Fonte di verità**: il codice C# di `src/HWWidget.Core` e `src/HWWidgetNext`. Dove la
  documentazione e il codice divergono, vince il codice; le divergenze note e i comportamenti
  "as-built" da decidere sono elencati in **§10**.
- **MUST / SHOULD / MAY**:
  - **MUST**: comportamento osservabile, formato dati, sicurezza, CLI, testi e formati numerici.
    Una deviazione è un difetto di riscrittura.
  - **SHOULD**: aspetto e resa visiva (proporzioni, colori, font, spaziature) fedeli alla
    versione WPF.
  - **MAY**: dettagli interni non osservabili (framework UI, IPC, struttura dei moduli).
- **Stati e valori sentinella**: `n/d` = dato non disponibile; `in attesa…` = dettaglio non
  ancora campionato; `—` = valore non ancora popolato prima del primo bind. Sono stringhe
  visibili all'utente.
- **Locale**: i formati numerici usano la **cultura corrente di Windows** (su `it-IT` il
  separatore decimale è la virgola: `1,0 MB/s`, `12,50 $`). Le stringhe di interfaccia sono
  nel catalogo a 14 lingue; i messaggi di stato dei servizi AI sono in italiano.
- **Isolamento dati**: `%LOCALAPPDATA%\HWWidgetNext`; la vecchia `%APPDATA%\HWWidget` non
  viene mai letta, se non su richiesta esplicita con `--import-legacy`.

---

## 1. Inventario funzionale

### 1.1 Aree e funzionalità

| Area | Funzionalità | Dettaglio |
|---|---|---|
| **Widget** | Finestre widget multiple | 1..64 widget, ciascuno con posizione, dimensioni, contenuto e stile propri; nessuna cornice; raggio 12; padding radice 12×10; bordo 1 px; trasparente al compositore. |
| | Posizionamento | Pixel fisici relativi all'area di lavoro del monitor (`Monitor` + `OffsetX/Y`); clamp nel monitor; multi-monitor; DPI per-monitor; prima apertura in alto a destra (24 px da bordo destro e superiore). |
| | Interazione | Trascinamento con tasto sinistro; ridimensionamento manuale dai 4 bordi/angoli (7 px); blocco posizione/dimensioni; menu contestuale completo; `Topmost`; `KeepOnDesktop` (Win+D); HUD click-through; rendering CPU opzionale. |
| | Fit | La vista si adatta all'altezza disponibile riducendo la scala fino a 0,2; lo spazio extra viene distribuito ai grafici; l'altezza cresce solo su modifica dell'utente. |
| **Layout e grafici** | 5 layout | `rows` (righe compatte), `cards` (card per elemento), `tiles` (tessere), `panel` (pannello a barre), `panelgraph` (pannello + grafici). |
| | 4 stili grafico | `Area`, `Line`, `Bars`, `Step` (scalini reali). Finestra 30/60/120/180/300/600 s (UI: 30/60/180/300/600). Campionamento 0,5/1/2 s. Larghezza/altezza grafico scalabili. |
| | Serie | Ring buffer 1200 campioni con timestamp UTC, condiviso fra rebuild della vista; auto-scala `max×1,15`; gradiente area; dissolvenza laterale; baseline; barre arrotondate; serie duale per rete/disco. |
| | Dettagli | Popup live (solo nei layout `panel`/`panelgraph`) per CPU/core, GPU/engine, RAM, volumi, rete; campionamento on-demand. |
| **Hub** | Controllo in stile Impostazioni | Finestra 980×720 (min 760×480, cap all'area di lavoro −40), sidebar 226 px, title bar 44 px; pagine: Aggiungi widget, una pagina per widget vivo, Impostazioni app; modifiche live. |
| | Aggiungi widget | 8 preset con etichetta, icona, descrizione e pulsante Crea. |
| | Pagina widget | Azioni (porta davanti, adatta altezza, chiudi), composizione (nome, layout, tema, materiale, elementi visibili, sezione AI con provider e budget, ordine), dimensioni (scala, testo, righe, larghezza, altezza, opacità), grafici (stile, durata, intervallo, larghezza, altezza), colori (6 misuratori), comportamento (topmost, desktop, blocco, HUD, rendering CPU, monitor). |
| | Impostazioni app | Lingua (14 lingue), chiavi/token AI con verifica, intervallo refresh AI, aggiornamenti, avvio con Windows, stato tray/HUD, manutenzione (chiudi tutti, esci, widget chiusi da riaprire), informazioni (cartella dati, versione, separazione dalla vecchia HWWidget). |
| **Sensori** | CPU | Utilizzo (`GetSystemTimes`), frequenza corrente (`CallNtPowerInformation`), nome e clock nominale (registro); core via PDH solo su richiesta. |
| | GPU | NVML (device 0) da percorsi assoluti di sistema: utilizzo, VRAM, temperatura, potenza/limite, clock, nome, numero device; engine via PDH solo su richiesta; senza NVML `n/d`. |
| | RAM | `GlobalMemoryStatusEx`; velocità configurata da SMBIOS tipo 17; nessun WMI. |
| | Disco | Throughput lettura/scrittura PDH; volumi fissi (`DriveInfo`) solo su richiesta con cache 5 s. |
| | Rete | Throughput e link da `GetIfTable2`; selezione NIC fisica/sticky; elenco interfacce solo su richiesta. |
| | Servizio | Thread dedicato; snapshot immutabili; intervallo minimo fra widget visibili; dorme senza widget; dettagli pesanti su maschera; AI fusa e pubblicata subito. |
| **AI / DeepSeek** | DeepSeek saldo | `GET https://api.deepseek.com/user/balance` con API key ufficiale. |
| | DeepSeek uso | `GET https://platform.deepseek.com/api/v0/usage/amount` e `/usage/cost` con token di sessione inserito a mano; modelli, token, cache hit/miss/out, richieste, costo per modello, giorni, costo oggi/mese, grafico 7 giorni. |
| | OpenAI / Anthropic | Costi del mese UTC e degli ultimi 7 giorni UTC tramite API di fatturazione, paginazione limitata, chiavi admin opzionali. |
| | Log CLI | Token totali da log locali Codex (`~/.codex/sessions`) e Claude (`~/.claude/projects`), senza chiavi e senza rete. |
| | Budget | Budget mensili USD per provider; il widget AI mostra "Rimasto" = budget − speso (OpenAI/Anthropic) e saldo (DeepSeek). |
| | Refresh | Automatico (5/15/60/180 min, default 15) o manuale; single-flight; timer 30 s; scansione log anche senza segreti. |
| | Segreti | 4 credenziali in `secrets.dat`, DPAPI CurrentUser + entropia, senza backup; mai precompilate in UI. |
| **Tray / hotkey / HUD** | Tray | Clic sinistro mostra/nascondi tutti i widget; doppio clic apre l'Hub; tasto destro menu contestuale; tooltip con stato HUD; palloncino di avviso HUD. |
| | Hotkey | `Ctrl+Alt+H`, fallback `Ctrl+Shift+H`; attiva/disattiva HUD su tutti i widget; se non registrabile mostra "non disponibile". |
| | Autostart | HKCU `Run\HWWidgetNext` = percorso eseguibile, solo su azione esplicita; nessuna auto-riparazione. |
| **CLI / avvio** | Flag | `--hub`, `--data-dir`, `--import-legacy`, `--legacy-dir`, `--force`, `--selftest`, `--version`, `--help`. |
| | Istanza singola | Mutex + evento per `(SID utente, data dir)`; seconda istanza chiede l'Hub e termina con 0. |
| | Avvio | Lingua, render mode, sampler, widget aperti (o `main`), tray, hotkey, timer AI, refresh iniziale AI, controllo aggiornamenti se configurato. |
| | Uscita | Salva posizioni, chiude Hub/widget, ferma servizi, rimuove tray/hotkey, termina. |
| **Sicurezza** | Rete | Solo HTTPS verso host fissi, niente redirect, risposte ≤4 MB, timeout 20 s, nessun header auth su host diversi, nessun dump in `%TEMP%`. |
| | Segreti | DPAPI CurrentUser + entropia, `CRYPTPROTECT_UI_FORBIDDEN`, file unico, nessun `.bak`, cancellazione con sovrascrittura. |
| | WebView | Nessuna WebView con contenuti remoti né raccolta automatica di token/cookie; nella riscrittura Tauri il WebView è **solo locale**. |
| | Aggiornamenti | Canale spento se la build non incorpora feed HTTPS + chiave pubblica ECDSA P-256; manifest firmato, anti-downgrade, hash/dimensione obbligatori, allowlist host, download esclusivo, conferma utente, nessuna modalità silenziosa. |
| | Dati locali | ID widget in allowlist, percorsi confinati, scritture atomiche, limiti di dimensione, import legacy dei soli widget. |
| **Installer** | Setup per-utente | `asInvoker`, payload SHA-256 verificato, installazione atomica con rollback, scorciatoie, voce di disinstallazione, disinstallazione con conferma e pulizia segreti. |
| **Localizzazione** | 14 lingue | Catalogo 143 voci; fallback IT/EN; `ar-SA` RTL; `language.txt`. |
| **Diagnostica** | Self-test e log | `--selftest` offline in directory temporanea casuale rimossa; `reports\error.log` ≤256 KB senza segreti. |
| **Import legacy** | Migrazione esplicita | Solo `settings*.json` da `%APPDATA%\HWWidget`; mai `keys.dat`, `.bak`, `webview`. |

### 1.2 Superfici utente

1. **Widget** (N finestre) — contenuto, menu contestuale, popup dettagli, blocco AI/DeepSeek,
   pulsante refresh DeepSeek.
2. **Tray** — icona, tooltip, menu, palloncino HUD.
3. **Hub di controllo** — 3 tipi di pagina, navigazione con stato, scorciatoie tastiera.
4. **Finestra aggiornamento** — conferma, download, annulla/riprova/chiudi.
5. **CLI / console** — version, help, selftest, import legacy.
6. **Installer** — GUI, `--verify`, `--uninstall`, `--update --wait-pid <pid>`.

---

## 2. Modello dati e persistenza

### 2.1 Percorsi e file

| Elemento | Percorso (relativo a `DataDir`) | Note |
|---|---|---|
| `DataDir` | default `%LOCALAPPDATA%\HWWidgetNext`; override `--data-dir <dir>` | Risolto a percorso assoluto; `EnsureDataDir` crea `DataDir` e `widgets\`. |
| Widget principale | `widgets\settings.json` | ID `main`. |
| Altri widget | `widgets\settings-<id>.json` | ID in allowlist. |
| Backup impostazioni | `widgets\<file>.json.bak` | Solo per i widget; ruotato a ogni salvataggio; usato in lettura se il principale è illeggibile. |
| Preferenze | `preferences.json` | Max 32 KB; nessun backup. |
| Lingua | `language.txt` | Contiene il codice (es. `it-IT`), trimmed; default `it-IT`. |
| Segreti | `secrets.dat` | Magic ASCII `HWN1` + blob DPAPI; max 64 KB; nessun backup; vedi §6.9. |
| Aggiornamenti | `updates\run-<guid>\HWWidgetNextSetup.exe` | Directory casuale per tentativo; cleanup su errore/annullamento. |
| Log errori | `reports\error.log` | Append `[yyyy-MM-dd HH:mm:ss] Tipo: messaggio` + stack; prima di scrivere, se >256 KB il file viene eliminato. Nessun segreto/corpo HTTP. |
| Legacy (sola lettura) | `%APPDATA%\HWWidget\settings*.json` | Solo su `--import-legacy`; override `--legacy-dir`. |

**Scrittura atomica** (`AtomicFile`): file temporaneo `.<nome>.<10 hex casuali>.tmp` nella
stessa cartella, `CreateNew`, `WriteThrough`, flush su disco, poi `File.Replace(tmp, target,
backup)`; se il target non esiste, `Move(tmp, target)` (ed eventuale backup vecchio rimosso);
in `finally` il tmp residuo viene eliminato. Gli errori di salvataggio dei segreti si
propagano al chiamante.

**Confini di sicurezza dei percorsi**: ID widget `^[A-Za-z0-9][A-Za-z0-9_-]{0,31}$`, max 32
caratteri; ogni percorso file viene risolto e deve stare sotto `widgets\` (confronto
case-insensitive con separatore finale). ID non validi: `Load`/`Save`/`WidgetFile` lanciano
eccezione (o `Delete` ignora). Max **64 widget**.

**ID**: `NewId()` prova `w2`..`w999`, poi `w` + 8 hex casuali; confronto case-insensitive con
gli ID usati. `UsedIds()` scansiona `widgets\settings*.json*`: ignora `.tmp`, tratta `.bak`
come il file omonimo, ricava `main` da `settings.json` e `<id>` da `settings-<id>.json`,
ordina case-insensitive. `OpenIds`/`ClosedIds` caricano e filtrano su `Closed`.

**Primo avvio / riapertura**: se non ci sono widget aperti, si imposta `main` con
`Closed=false`, lo si salva e lo si apre. I widget chiusi restano salvati e riapribili
dall'Hub ("Widget chiusi" → "Riapri").

### 2.2 Serializzazione JSON

`System.Text.Json` con: `WriteIndented=true`, `PropertyNamingPolicy=CamelCase`,
`PropertyNameCaseInsensitive=true`, `DefaultIgnoreCondition=WhenWritingNull`, `MaxDepth=32`,
commenti `Skip`, trailing comma ammessi. Enum serializzati come **stringhe** con i nomi C#
(`Rows`, `Cards`, `Tiles`, `Panel`, `PanelGraph`; `Area`, `Line`, `Bars`, `Step`; `System`,
`Dark`, `Light`; `Blur`, `Mica`, `MicaAlt`, `Acrylic`, `None`). Proprietà sconosciute ignorate.
Limite di lettura configurazione widget: **256 KB**; preferenze 32 KB; segreti 64 KB; file
legacy 256 KB. I file di configurazione sono UTF-8 (senza BOM in scrittura).

### 2.3 `WidgetConfig` — schema 2

Campi serializzati (tutti in camelCase; `IsPanelLayout`, `Elements`, `DisplayName` sono
derivati e **non** serializzati):

| Campo | Tipo | Default | Normalizzazione (`Sanitized`) / semantica |
|---|---|---|---|
| `schema` | int | `2` | Sempre riscritto a `2`. |
| `id` | string | `"main"` | Se non valido secondo allowlist → `"main"`. |
| `name` | string | `""` | Trim, rimozione caratteri di controllo, max 64 caratteri. Vuoto = nome derivato. |
| `hasPosition` | bool | `false` | Se `false`, posizione iniziale automatica e poi salvata. |
| `monitor` | string? | `null` | Trim, controllo, max 64; vuoto → `null`; `null` omesso nel JSON. |
| `offsetX` | double | `0` | Finito, clamp `[-100000, 100000]`; altrimenti default 0. |
| `offsetY` | double | `0` | Idem. |
| `width` | double | `360` | Finito, clamp `[140, 4000]`; non finito → 360. |
| `height` | double | `170` | Finito, clamp `[70, 2000]`; non finito → 170. |
| `showNetwork` | bool | `true` | Elemento `net`. |
| `showCpu` | bool | `true` | Elemento `cpu`. |
| `showGpu` | bool | `true` | Elemento `gpu`. |
| `showRam` | bool | `true` | Elemento `ram`. |
| `showDisk` | bool | `true` | Elemento `disk`. |
| `showAi` | bool | `false` | Elemento `ai`. |
| `showDeepSeek` | bool | `false` | Elemento `ds`. |
| `showSecondary` | bool | `true` | Mostra metriche secondarie (frequenza, link, temperatura, watt, velocità RAM). |
| `showTitle` | bool | `false` | Titolo "HW Widget" nel pannello (solo `panel`/`panelgraph`). |
| `aiProviders` | string[] | `["deepseek","openai","anthropic"]` | Filtrata su `deepseek/openai/anthropic`, deduplicata, ordine preservato. |
| `aiBudgets` | map<string,double> | `{}` | Rimuove chiavi non provider, valori non finiti, `<0` o `>1_000_000`. Budget in USD. |
| `order` | string[] | `[]` | Filtrata su `net/cpu/gpu/ram/disk/ai/ds`, deduplicata, ordine preservato. |
| `layout` | enum | `Rows` | Valore non definito → `Rows`. |
| `graphStyle` | enum | `Area` | Valore non definito → `Area`. |
| `theme` | enum | `System` | Valore non definito → `System`. |
| `backdrop` | enum | `Blur` | Valore non definito → `Blur`. |
| `panelOpacity` | double | `0.45` | Finito, clamp `[0, 1]`; non finito → 0,45. |
| `textScale` | double | `1` | Finito, clamp `[0.6, 2.2]`. |
| `rowScale` | double | `1` | Finito, clamp `[0.6, 3]`. |
| `uiScale` | double | `1` | Finito, clamp `[0.5, 2.5]`. |
| `colors` | map<string,string> | `{}` | Chiavi ammesse: `cpu,gpu,ram,disk,net,ds`. Valore valido: `"auto"` oppure `#RRGGBB` esattamente 7 caratteri con cifre esadecimali; altrimenti la voce viene rimossa. |
| `graphWidthScale` | double | `1` | Finito, clamp `[0.3, 4]`. |
| `graphHeightScale` | double | `1` | Finito, clamp `[0.4, 3]`. |
| `graphSeconds` | int | `60` | Ammessi `30, 60, 120, 180, 300, 600`; altrimenti 60. La UI espone 30/60/180/300/600 (non 120). |
| `intervalSeconds` | double | `1` | Ammessi `0.5, 1, 2`; altrimenti 1. |
| `topmost` | bool | `true` | Sempre in primo piano. |
| `keepOnDesktop` | bool | `false` | Owner desktop (Win+D). |
| `locked` | bool | `false` | Blocca spostamento e ridimensionamento. |
| `clickThrough` | bool | `false` | HUD: il widget non riceve clic. |
| `closed` | bool | `false` | Widget chiuso ma conservato; riapertura dall'Hub. |
| `softwareRender` | bool | `true` | Rendering CPU (WPF `SoftwareOnly`); default attivo. |

**Derivati**:

- `IsPanelLayout = layout is Panel or PanelGraph`.
- `Elements`: vedi sotto.
- `DisplayName`: se `Name.Trim()` non è vuoto → quello; altrimenti se nessun elemento visibile →
  `"VUOTO"`; altrimenti se `net,cpu,gpu,ram,disk` sono tutti visibili e `ai`/`ds` non lo sono →
  `"TUTTO"`; altrimenti etichette degli elementi visibili unite con `"+"` nell'ordine fisso
  **CPU, GPU, RAM, DISCO, RETE, AI, DEEPSEEK** (non l'ordine elementi).
- `ColorOf(el)`: `colors[el]` se presente e diverso da `"auto"`, altrimenti `"auto"`.
- `AiBudget(provider)`: `aiBudgets[provider]` se `>0`, altrimenti `0`.
- `SetElementVisible(key,on)` / `IsElementVisible(key)` per le 7 chiavi.

**Ordinamento `Elements` (MUST)**:

```text
visible = [net se ShowNetwork, cpu se ShowCpu, gpu se ShowGpu, ram se ShowRam,
           disk se ShowDisk, ai se ShowAi, ds se ShowDeepSeek]
base    = Order se Order non vuota
          altrimenti (DefaultRowOrder se non pannello: net,cpu,gpu,ram,disk,ai,ds
                      DefaultPanelOrder se pannello: cpu,gpu,ram,disk,net,ai,ds)
risultato = [k in base se k in visible e non già aggiunto] + [k in visible non ancora aggiunto]
```

`MoveElement(key, delta)` scambia l'elemento con il vicino nell'ordine visibile corrente e
salva in `Order` l'intero ordine risultante (solo elementi visibili). Un elemento nascosto e
poi riattivato torna in coda se non era in `Order`. Almeno un elemento deve restare visibile:
se tutti i booleani sono `false`, `Sanitized()` riaccende `ShowCpu`.

**Normalizzazione**: `Sanitized()` è idempotente, modifica in-place e restituisce `this`;
viene invocata su load, save, applicazione configurazione e dopo ogni modifica da menu/Hub.
`Clone()` è un round-trip JSON. `double.IsFinite` è condizione preliminare di ogni clamp;
`NaN`/`±Infinity` ricadono nel default.

### 2.4 Preferenze e lingua

`preferences.json`: `{ "schema": 1, "refreshMinutes": 15, "checkUpdatesOnStartup": true }`.
Normalizzazione: `schema=1`; `refreshMinutes` deve essere `5`, `15`, `60` o `180`, altrimenti
15. `checkUpdatesOnStartup` booleano. Scrittura atomica senza backup; load fallito → default.

`language.txt`: codice di una delle 14 lingue; se assente/illeggibile/non valido → `it-IT`.
`Loc.Set(code)` valida, imposta e persiste (errore di scrittura ignorato).

### 2.5 Segreti (cenni; dettaglio in §6.9)

`AiSecrets` con 4 campi (`deepSeekApiKey`, `deepSeekUsageToken`, `openAiAdminKey`,
`anthropicAdminKey`), serializzato in camelCase, cifrato DPAPI e preceduto dal magic `HWN1`.
File unico `secrets.dat`; nessun backup; nessuna copia in `widgets\`, `reports\` o `updates\`.

---

## 3. Preset (8)

Unica fonte: `WidgetPresets.All`, usata da tray ("Nuovo widget"), menu contestuale del widget,
Hub ("Aggiungi widget"). I preset non possono divergere tra le tre superfici.

| # | Chiave | Etichetta | Icona MDL2 | Layout | Elementi visibili | Descrizione |
|---|---|---|---|---|---|---|
| 1 | `null` | TUTTO | `\uE7F4` | `Rows` | `net, cpu, gpu, ram, disk` | CPU, GPU, RAM, disco e rete in un unico pannello. |
| 2 | `cpu` | CPU | `\uE950` | `Tiles` | `cpu` | Utilizzo e frequenza della CPU. |
| 3 | `gpu` | GPU | `\uE7FC` | `Tiles` | `gpu` | Utilizzo, temperatura e VRAM della scheda video. |
| 4 | `ram` | RAM | `\uE964` | `Tiles` | `ram` | Memoria utilizzata e frequenza. |
| 5 | `net` | RETE | `\uE968` | `Rows` | `net` | Upload e download dell'adattatore attivo. |
| 6 | `cpugpu` | CPU+GPU | `\uE9D9` | `Cards` | `cpu, gpu` | Due schede con i dati principali. |
| 7 | `ai` | AI | `\uE945` | `PanelGraph` | `ai` | Budget rimasto, budget consumato e token totali di DeepSeek, ChatGPT e Claude (solo numeri). |
| 8 | `ds` | DEEPSEEK | `\uE9D2` | `PanelGraph` | `ds` | Saldo, spesa di oggi e del mese, token e cache hit per modello, con grafico giornaliero. |

**Creazione di un nuovo widget** (`NewWidget(key)`): se `key` è `null` o sconosciuto si usa il
preset TUTTO; si assegna `Id = NewId()`, `Closed=false`, si applica il preset (sotto), si
normalizza, si salva e si apre la finestra. Se sono già aperti 64 widget: messaggio
"Limite di 64 widget raggiunto." e nessuna creazione. L'Hub, dopo la creazione, naviga alla
pagina del nuovo widget.

**Applicazione preset** (`WidgetPresets.Apply`), usata da tray/Hub/creazione:

1. `Layout = preset.Layout`;
2. `Name = preset.Label`;
3. per tutte le 7 chiavi `SetElementVisible(key, preset.Elements.Contains(key))` — quindi
   spegne anche AI/DeepSeek e il Disco per i preset che non li prevedono;
4. se `preset.Key` è `ai` o `ds`: `ShowTitle = false`, `PanelOpacity = 0.45`.
5. Non modifica `Order`, `AiProviders`, `AiBudgets`, `Colors`, `Topmost`, `ShowSecondary`,
   dimensioni, tema, materiale, scala, intervallo.

**Applicazione da menu contestuale** (`ApplyMenuPreset`): comportamento *as-built* diverso —
cambia solo la visibilità degli elementi e, per `ai`/`ds`, il layout a `PanelGraph`; **non**
cambia il nome né `ShowTitle`/`PanelOpacity`. Vedi §10 per il difetto "Preset: Tutto" e la
decisione raccomandata.

---

## 4. Layout, grafici e componenti della vista

### 4.1 Regole comuni

- **Unità**: `fit` ∈ [0.2, 1] è il fattore di adattamento; `u = clamp(larghezzaInterna/211,
  0.62, 2.4) × TextScale × UiScale × fit` (unità pannello); `ts = TextScale × UiScale × fit`;
  `rs = RowScale × UiScale × fit`. Nei layout `rows`/`cards`/`tiles` si usano `ts` e `rs`; nei
  layout a pannello la scala base è `u`, con spaziature verticali `u×rs` (`ts` non si usa).
- **Altezze/grafici**: `extraGraphHeight` è lo spazio extra assegnato a ciascun grafico
  (0 di default); l'altezza di ogni grafico è `base + extra`.
- **Font**: UI `Segoe UI Variable Text, Segoe UI`; mono `Cascadia Mono, Consolas`; icone
  `Segoe MDL2 Assets`. Testi mono in `Semibold` di default; `TextTrimming=CharacterEllipsis`.
- **Palette** (ARGB): vedi §4.11. Sfondo card/overlay dipende da `Palette.Card`; overlay per
  pannelli DeepSeek: nero con alpha vari in tema chiaro, bianco in tema scuro.
- **Colori misuratori**:
  - **Layout rows/cards/tiles**: si usa `ElementColor(el, fallback)` = colore custom se
    impostato (per `net` e `disk` lo stesso colore custom sostituisce entrambe le tinte
    down/up o read/write; per `cpu` sostituisce sia utilizzo sia frequenza; per `gpu` tutte le
    righe; per `ram` memoria e velocità), altrimenti le tinte fisse della palette.
  - **Layout panel/panelgraph**: le righe metriche con barra (CPU Uso, GPU Uso/Temp/VRAM, RAM
    Uso) usano `MeterColor`: colore custom del misuratore se impostato, altrimenti soglia:
    temperatura `≥80 °C` rosso, `≥60 °C` ambra, altrimenti verde; altri `≥85%` rosso,
    `≥60%` ambra, altrimenti verde. Valore, riempimento barra e grafico usano lo stesso tono.
    Le coppie disco/rete usano `ElementColor` (custom o NetDown/Watt/NetUp).
- **Bind**: `Bind(snapshot, pushSamples=true)` aggiorna testi/barre/grafici e, se `pushSamples`,
  accoda i campioni nelle serie. `pushSamples=false` si usa al primo bind/ricostruzione e
  quando la finestra torna visibile. Timestamp strettamente crescenti: un replay con
  timestamp ≤ ultimo viene ignorato. Dopo `Dispose`, `Bind` è inerte.
- **Serie**: `WidgetSeriesStore` per finestra (condiviso fra rebuild); `SeriesBuffer` con
  capacità 1200; timestamp UTC; `WindowStartIndex` inclusivo a ritroso dall'ultimo campione.
  Chiavi: `rows.<el>.main`, `cards.<el>.<i>`, `tiles.<el>.main`, `panel.<chiave>`,
  `panel.disk.l/r`, `panel.net.l/r`, `ds.days`.
- **Aggiornamento UI**: lo snapshot è consegnato alla finestra solo se visibile e se
  `(ora − ultimoBind) ≥ IntervalSeconds − 0.02 s`; ogni bind accoda un campione per serie.
  Il sampler può essere più veloce (intervallo minimo fra i widget visibili), ma il widget
  disegna al proprio `IntervalSeconds`. Alla riapparizione: bind senza push.
- **AI/DeepSeek**: il refresh AI è richiesto dalla shell; la vista non fa mai chiamate.

### 4.2 Layout `rows` — righe compatte

Per ogni elemento in `Elements`, una riga `Grid` minima `30 × rs`:

| Elemento | Etichetta | Testo valore (mono 12,5×ts) | Grafico | Scala grafico |
|---|---|---|---|---|
| `net` | `NET` | `↓ {Rate(down)}  ↑ {Rate(up)}` (due spazi) | duale: A=down, B=up; altezza `max(8, 30×rs−4)×GraphHeightScale`; chiave `rows.net.main` | auto (VMax=0) |
| `cpu` | `CPU` | `{Percent(usage,0)} · {Gigahertz(current)}` (freq omessa se non >0) | A=usage%; `rows.cpu.main` | fissa 100 |
| `gpu` | `GPU` | `{Percent(util,0)} · {Memory(used,total)}` + ` · {Watts(W)}` solo se `ShowSecondary`; se assente `n/d` | A=util%; `rows.gpu.main` (assente → 0) | fissa 100 |
| `ram` | `RAM` | `{Memory(used,total)}` + ` · {SpeedText}` solo se `ShowSecondary` e velocità non vuota | A=usage%; `rows.ram.main` | fissa 100 |
| `disk` | `DISCO` | `L {Rate(read)} · S {Rate(write)}` | duale: A=read, B=write; `rows.disk.main` | auto |
| `ai` | — | blocco AI (non in riga, senza grafico) | — | — |
| `ds` | `DEEPSEEK` | `Saldo {saldo} · Speso {speso}` | — | — |

- Etichetta a sinistra (10,5×ts, bold, dim, margine destro 10), valore centrale, grafico a
  destra con larghezza proporzionale a `max(0.05, GraphWidthScale)` (colonna star) e margine
  sinistro 8.
- `ShowSecondary=false` in `rows`: toglie i watt dalla riga GPU e la velocità dalla riga RAM;
  per `net` (upload), `cpu` (frequenza) e `disk` (scrittura) il testo resta invariato.
  `ShowSecondary` agisce anche su cards/tiles/panel come indicato nelle rispettive sezioni.
- `ds` in `rows`: etichetta + valore; refresh assente.
- `ai` in `rows`: il blocco AI è inserito direttamente nello stack, senza card.

### 4.3 Layout `cards` — card per elemento

Una card per elemento (raggio 10, sfondo `Palette.Card`, padding `12×fit, 8×fit, 12×fit,
10×fit`, margine inferiore `6×fit`), titolo dell'elemento in alto a destra (17×ts, bold, dim,
margine destro 2, basso 2). Righe con valore grande a sinistra (mono 20×ts, `MinWidth 96×ts`,
min altezza `34×rs`) e grafico a destra (altezza `26×rs×GraphHeightScale`, margine sinistro 10,
larghezza star `max(0.05, GraphWidthScale)`).

| Elemento | Righe (valore) | Grafici presenti (indice riga) | Auto-scala (VMax=0) | Chiavi |
|---|---|---|---|---|
| `net` | down; up; link (`LinkRate(link) · {AdapterName}`) se `ShowSecondary` | 0, 1 | righe 0 e 1 | `cards.net.0/1` |
| `cpu` | `%`; `GHz` se `ShowSecondary` | 0, 1 | riga 1 (freq) | `cards.cpu.0/1` |
| `gpu` | `%`; `Memory`; `W` se `ShowSecondary` | 0, 1, 2 | riga 2 (watt) | `cards.gpu.0/1/2` |
| `ram` | `Memory`; `SpeedText` se `ShowSecondary` | 0 | no (fissa 100) | `cards.ram.0` |
| `disk` | `L {Rate(read)}`; `S {Rate(write)}` | 0, 1 | righe 0 e 1 | `cards.disk.0/1` |
| `ai` | card "AI" (titolo in alto a destra) + blocco AI | — | — | — |
| `ds` | card "DEEPSEEK" compatta: Saldo, Speso | — | — | — |

- Per `net` il testo della riga 2 è `{LinkRate} · {AdapterName}` (o solo link se adapter vuoto;
  stringa vuota se link non noto → riga nascosta). Testi riga: `↓…`, `↑…`, `L …`, `S …`.
- Righe nascoste se `i ≥ righe disponibili` o se `i>0` e testo vuoto (es. RAM senza velocità,
  rete senza link). Valore vuoto mostrato come `—`. GPU assente: riga 0 `n/d`, righe 1-2
  nascoste; grafico riga 0 a 0.
- Card DeepSeek compatta: titolo `DEEPSEEK`; due righe con etichetta `Saldo` e `Speso` (10,5×ts,
  bold, dim) e valore a destra (17×ts, bold, mono); colori: Saldo = accent DeepSeek (testo
  chiaro in tema chiaro), Speso = verde hit (testo chiaro in tema chiaro).

### 4.4 Layout `tiles` — tessere

- I soli elementi metrici (`net,cpu,gpu,ram,disk`) formano una `UniformGrid` con **1 colonna se
  il conteggio delle metriche è 1, altrimenti 2**; `ai` e `ds` interrompono la griglia e sono
  card a piena larghezza nel punto dell'ordine in cui compaiono (AI: card "AI" + blocco AI; DS:
  card compatta DeepSeek). Ordine complessivo preservato.
- Tessera (raggio 10, `Palette.Card`, padding `10×fit, 8×fit, 10×fit, 10×fit`, margine 4,
  min altezza implicita): icona elemento (15×ts, dim), nome (10×ts, bold, dim), valore
  principale (26×ts, bold, mono), barra (solo se `HasBar`; nascosta per `disk`; traccia
  `3×fit`, raggio 2, sfondo `Palette.Track`; riempimento colore della prima riga; frazione
  `Bar`), grafico (altezza `18×ts×GraphHeightScale`, margine top 2; chiave `tiles.<el>.main`;
  VMax=0 per `net`/`disk`, 100 altrimenti), testo secondario (10×ts, dim).
- Valore principale/secondario per elemento:

| Elemento | Principale | Secondario | Barra (`HasBar` / frazione) |
|---|---|---|---|
| `net` | `Rate(down)` | `↑ {Rate(up)}` | sì se link noto; `clamp(down × 8 / link, 0, 1)` |
| `cpu` | `Percent(usage,0)` | `Gigahertz(current)` se >0 | sì; `usage/100` |
| `gpu` | `Percent(util,0)` (o `n/d`) | `Memory · Watts` (se `ShowSecondary`) oppure `Memory`; `n/d` assente | sì; `util/100` (assente → 0) |
| `ram` | `Percent(usage,0)` | `Memory` + (` · ` + `SpeedText` se `ShowSecondary` e non vuota) | sì; `usage/100` |
| `disk` | `Rate(read)` | `S {Rate(write)}` | no |

- Barra: quando `HasBar` è falso la traccia viene nascosta; il valore della frazione è clampato
  [0,1].

### 4.5 Layout `panel` e `panelgraph` — pannello a sezioni

- **Titolo** (solo se `ShowTitle`): riga con icona `\uE945` (13×u) + testo `HW Widget`
  (13×u, bold, colore testo), margine `(2×u, 0, 0, 5×u)`.
- **Sezione** per elemento in `Elements`, margine inferiore `10×u×rs`:
  - **Header**: icona elemento (11,5×u, dim) + nome (11,5×u, bold, testo); per `cpu,gpu,ram,
    disk,net` pulsante dettagli (`\uE946`, tooltip e nome accessibile `Dettagli {NOME}`); per
    `ds` pulsante refresh (`\uE72C`, tooltip `Aggiorna saldo, token e API`) allineato a destra.
    Header margine `(2×u, 0, 0, 3×u×rs)`.
  - **Corpo**: card raggio `9×u`, sfondo `Palette.Card`, padding `(12×u, 9×u×rs, 12×u,
    4×u×rs)`. **Eccezione**: `ds` non è racchiuso nella card di sezione; usa le proprie
    sotto-card. `ai` è dentro la card.
- **Righe metriche** (`cpu`, `gpu`, `ram`): etichetta (10×u, dim) a sinistra, valore (mono
  12×u, semibold, a destra); barra sotto (traccia `8,5×u×rs`, raggio metà altezza; riempimento
  stesso colore del tono; frazione `p/100`); grafico solo in `panelgraph`:
  `24×u×GraphHeightScale`, margini orizzontali `−12×u`, top `6×u×rs`, bottom
  `3×fit` se ultima riga altrimenti 0, chiave `panel.<chiave>`, VMax `0` per la temperatura,
  `100` altrimenti, colore = tono. Margine inferiore fra righe `14×u×rs`.

| Elemento | Riga | Etichetta | Testo valore | % barra | Valore grafico | VMax |
|---|---|---|---|---|---|---|
| `cpu` | `cpu.use` | `Uso` | `Percent(usage,1)` | `usage` | `usage` | 100 |
| `gpu` | `gpu.use` | `Uso` | `Percent(util,1)` (o `n/d`) | `util` | `util` | 100 |
| `gpu` | `gpu.temp` (solo se `ShowSecondary`) | `Temp` | `Temperature(temp)` (o `n/d`) | `temp` | `temp` | auto |
| `gpu` | `gpu.vram` | `VRAM` | `Memory(used,total)` se totale>0 (o `n/d`) | `used×100/total` | `used×100/total` | 100 |
| `ram` | `ram.use` | `Uso` | `Memory(used,total)` | `usage` | `usage` | 100 |

  Se GPU assente: testi `n/d`, percentuali 0, grafici a 0 (le righe restano). `panel` non
  mostra questi grafici; `panelgraph` sì.
- **Coppie** (`disk`, `net`): due colonne uguali; etichetta centrata 10×u dim, valore mono
  12,5×u semibold centrato; grafici solo in `panelgraph`, altezza `22×u×GraphHeightScale`,
  margine top `5×u×rs`, margine orizzontale esterno `−12×u`, bottom `3×fit`, VMax=0, chiavi
  `panel.<el>.l` (sinistra) e `panel.<el>.r` (destra). Margine verticale riga `3×u×(rs−1)`.

| Elemento | Sinistra | Destra | Colori (default) |
|---|---|---|---|
| `disk` | `Lettura` → `Rate(read)` | `Scrittura` → `Rate(write)` | sinistra `NetDown`, destra `Watt` |
| `net` | `Upload` → `Rate(up)` | `Download` → `Rate(down)` | sinistra `NetUp`, destra `NetDown` |

  Un colore custom per `disk`/`net` sostituisce entrambe le tinte.
- **`ai`**: blocco AI in scala pannello.
- **`ds`**: pannello DeepSeek completo (§4.7), sempre con il grafico giornaliero (anche in
  layout `panel`).

**Conteggio grafici** (usato dai test di parità; `ShowSecondary` influenza cards/panelgraph):

| Layout | Grafici |
|---|---|
| `rows` | 1 per ciascun elemento metrico (`net,cpu,gpu,ram,disk`) |
| `tiles` | 1 per ciascun elemento metrico |
| `cards` | `net`: 2; `cpu`: 2 se secondarie altrimenti 1; `gpu`: 3 se secondarie altrimenti 2; `ram`: 1; `disk`: 2; `ai`/`ds`: 0 |
| `panel` | 1 solo se `ds` è visibile (grafico giornaliero) |
| `panelgraph` | `cpu`:1; `gpu`: 3/2; `ram`:1; `disk`:2; `net`:2; `ds`:1; `ai`:0 |

### 4.6 Blocco AI (elemento `ai`)

- Se `aiProviders` è vuota: testo `Nessun fornitore attivo` (10,5×s, dim, margine verticale 2×v).
- Altrimenti, per ciascun provider nell'ordine di `aiProviders`:
  - intestazione: `deepseek` → `DeepSeek` colore `Ok`; `openai` → `ChatGPT` colore `NetDown`;
    `anthropic` → `Claude` colore `Watt`; 11,5×s semibold; margine top `9×v` (tranne il primo),
    bottom `4×v`;
  - tre righe etichetta/valore: `Rimasto`, `Consumato`, `Token totali`; etichetta 10,5×s dim,
    valore mono 12×s semibold a destra, colore del provider; margine bottom `6×v` (tranne
    l'ultima).
- Valori (MUST):

| Provider | Rimasto | Consumato | Token totali |
|---|---|---|---|
| `deepseek` | `ai.deepSeekBalance` oppure `ai.deep.balance` oppure `n/d` | `ai.deepSeekSpent` oppure `ai.deep.spent` oppure `n/d` | `n/d` |
| `openai` | se budget>0 e `openAiMonth` non vuoto e valore finito: `Money(max(0, budget − openAiMonthValue))`; altrimenti `n/d` | `openAiMonth` oppure `n/d` | `codexTokens` oppure `n/d` |
| `anthropic` | come OpenAI con `anthropicMonth`/`anthropicMonthValue` | `anthropicMonth` oppure `n/d` | `claudeTokens` oppure `n/d` |

- `s = ts` (rows/cards/tiles) oppure `u` (panel); `v = (panel ? u : 1) × rs`.
- Nel layout `cards` e `tiles` il blocco AI è preceduto dal titolo `AI` (17×ts, bold, dim,
  allineato a destra) dentro una card; in `rows` è senza card; in `panel` è dentro la card di
  sezione con titolo di sezione.

### 4.7 Blocco DeepSeek (elemento `ds`)

Formato completo nei layout `panel`/`panelgraph` (in `rows` riga compatta, in `cards`/`tiles`
card compatta; vedi sopra).

1. **Card saldo** (overlay alpha `0x14`, raggio `8×u`, padding `9×u, 7×u`, margine bottom
   `6×u×rs`):
   - header: icona denaro `\uE8C7` (10×u, dim), etichetta `Saldo` (9×u, dim), a destra chip
     `disponibile` / `non disponibile` (8,5×u semibold, raggio `7×u`, padding `7×u/1.5×u`,
     sfondo tinta `0x2E`; verde hit se disponibile, ambra se non disponibile; chip visibile
     solo se c'è un saldo, `Deep.Balance` o `ai.deepSeekBalance`);
   - importo: 16×u semibold, colore accent DeepSeek (testo chiaro in tema chiaro); se
     `Deep.Balance` non vuoto → `CurrencyMoney(Deep.BalanceValue, Deep.Currency)`; altrimenti
     `ai.deepSeekBalance`; altrimenti `n/d`;
   - coppia `Oggi` (icona sole `\uE706`) e `Mese` (icona calendario `\uE787`): box overlay
     `0x18`, raggio `6×u`, padding `7×u, 5×u, 7×u, 6×u`; etichetta 8,5×u dim; valore 11×u
     semibold ambra; testi `Deep.TodayCost`/`n/d` e `Deep.MonthCost`/`n/d`.
2. **Righe modello** (fino a `DsMaxModels = 3`, nell'ordine di `Deep.Models`, già ordinati per
   token decrescenti): box overlay `0x14`, raggio `8×u`, padding `9×u, 7×u`, margine bottom
   `5×u×rs`. Badge circolare `19×u` (tinta `0x2E` + icona `\uE945`); nome (10,5×u bold);
   costo `CurrencyMoney(model.Cost, currency)` (10,5×u bold a destra); token
   `CompactTokens(model.Tokens) + " token"` (8,5×u dim); `{HitPct:0}% cache hit` (8,5×u, colore
   del tono); barra `3,5×u` raggio `2×u` con frazione `model.Tokens / somma token modelli`
   (minimo 2 px se >0). Colori per indice: 0 = accent DeepSeek, 1 = viola `#A855F7`
   (testo chiaro `#7E3BD1`), 2 = verde `#30C47A` (testo chiaro `#1B8A53`). Modelli in eccesso:
   box nascosto.
3. **Andamento giornaliero**: card overlay `0x14` (raggio 8×u, padding 9×u/7×u, margine bottom
   6×u×rs), **visibile solo se `Deep.Days.Count > 0`**; header icona trend `\uE9D2` + `Consumo`
   (9×u dim) + a destra `Totale {CompactTokens(somma token degli ultimi ≤7 giorni)}`; grafico a
   barre (`GraphStyle.Bars`, VMax auto, finestra `7×86400+1` s, altezza
   `max(8, 34×u×GraphHeightScale + extraGraphHeight)`, colore accent DeepSeek, baseline
   `Palette.Track`), con sopra i valori `ChartLabel(day.Tokens)` e sotto le date
   `day.Label` (o `dd/MM` cultura corrente), font `max(6.5, 7.5×u)`, semibold dim, centrati;
   vengono mostrati gli ultimi ≤7 giorni di `Deep.Days`; la serie `ds.days` viene svuotata e
   ripopolata con timestamp consecutivi di 1 giorno ancorati all'ultimo giorno alle 00:00 UTC
   (così la finestra include esattamente le ultime 7 voci anche con giorni mancanti);
   l'aggiornamento avviene solo se cambia la firma dei dati (giorni/token/costi/label).
   Il grafico viene contato in `GraphCount` anche nel layout `panel`.
4. **Hint** (solo se `!Deep.HasUsage`): testo `token di utilizzo non impostato o non valido ·
   Hub → Impostazioni app` (9×u dim, centrato, wrap, visibile).

### 4.8 Popup dettagli (`DetailPopup`)

- Presente **solo** nei layout `panel`/`panelgraph`, come pulsante icona `\uE946` nell'header
  di `cpu`, `gpu`, `ram`, `disk`, `net`. Tooltip e nome accessibile `Dettagli {ELEMENTO}`.
- Popup ancorato sotto il pulsante (animazione slide, offset verticale `6×u`), `StaysOpen =
  false` (chiusura clic fuori), `Esc` chiude; un solo popup aperto per widget; un clic sul
  pulsante che ha già aperto il popup lo chiude (soppressione riapertura entro 250 ms); la
  chiusura per rebuild/Dispose notifica la fine della richiesta.
- Card esterna: sfondo `Palette.Panel` con alpha `0xF2`, bordo `Palette.PanelBorder` 1 px,
  raggio `10×u`, padding 1, margine 8, ombra; card interna `Palette.Card`, raggio `9×u`,
  padding `(10×u, 8×u, 10×u, 9×u)`; `MinWidth 170×u`, `MaxWidth 270×u`; contenuto in
  `ScrollViewer` `MaxHeight 320×u`; titolo `{ELEMENTO} · Dettagli` (9×u semibold dim); righe
  etichetta 9×u dim + valore mono 9×u semibold a destra; righe con percentuale: barra `3×u`
  con frazione clampata e colore del tono; contenuto ricostruito solo se cambia la firma
  strutturale (numero e nomi di core/engine/volumi).
- Contenuti:
  - **CPU**: `Totale` → `Percent(usage,0)` con barra; se nessun core: `Core` → `in attesa…`;
    altrimenti una riga per core con il nome (`Core 0`, `G0 Core 0`, …) e `Percent(p,0)` con barra.
  - **GPU**: se non disponibile: `Uso` → `n/d`, `GPU` → `n/d`; se disponibile: `Uso` →
    `Percent(util,0)` con barra; se nessun engine: `Engine` → `in attesa…`; altrimenti righe
    `{Engine.Name}` → `Percent(engine.Percent,0)` con barra.
  - **RAM**: `Frequenza` → `SpeedText` o `n/d`; `Memoria` → `Memory(used,total)`.
  - **Dischi**: se nessun volume: `Dischi` → `in attesa…` se `Disk.Available` altrimenti `n/d`;
    altrimenti per volume: `{Name} · {TotalGb:0.0} GB` → `{FreeGb:0.0} GB liberi` (o `n/d` se
    il volume non è più nella lista).
  - **Rete**: `Adattatore` → `AdapterName` o `n/d`; `Link` → `LinkRate(link)`.
- Apertura/chiusura del popup comunica alla shell la `DetailKind` (`CpuCores=1`,
  `GpuEngines=2`, `Volumes=4`, `Network=8`); la maschera inviata al sampler è l'unione dei
  dettagli richiesti dai widget; `None` quando nessun popup è aperto.

### 4.9 Finestra widget, geometria e fit

- **Stile finestra**: `WindowStyle=None`, `ResizeMode=NoResize`, `ShowInTaskbar=False`,
  `AllowsTransparency=False`, sfondo compositore trasparente, `WS_EX_NOACTIVATE |
  WS_EX_TOOLWINDOW`, `WM_NCCALCSIZE` gestito; radice `Border` raggio 12, padding `12,10`,
  bordo 1, sfondo calcolato; `Topmost` dal config. Non compare in taskbar/Alt-Tab e non ruba
  il focus.
- **Materiali** (`Backdrop.Apply` + `ApplySurface`):
  - Attributi DWM comuni: dark mode = !IsLight, corner preference = 2 (round), border color =
    `DWMWA_COLOR_NONE`.
  - `Blur` (default, "Acrylic sfocato"): DWM system backdrop `NONE`; `SetWindowCompositionAttribute`
    con `ACCENT_ENABLE_ACRYLICBLURBEHIND` (o `ENABLE_BLURBEHIND` se `legacy ≤ 0.02`), tinta
    `ABGR(alpha, Panel)`; `legacy = clamp(0.01 + 0.89×PanelOpacity, 0, 1)`; alpha tinta =
    `round(clamp(legacy×0.55, 0, 1)×255)`; alpha sfondo radice = `clamp(legacy×0.45, 0, 0.9)`.
  - `Mica` → system backdrop 2; `MicaAlt` → 4; `Acrylic` → 3; `None` → 1; accent disabilitato;
    alpha sfondo radice = `PanelOpacity` (per `None`: `max(PanelOpacity, 0.85)`).
  - Bordo radice = `Palette.PanelBorder`.
- **Posizione iniziale** (`HasPosition=false`): area di lavoro del monitor primario; `x =
  workingArea.Right − larghezzaFinestra − 24`, `y = workingArea.Top + 24`; altezza =
  `max(MinHeight, FitHeightFrom(natural))`; poi salva posizione (imposta `HasPosition=true`).
- **Ripristino** (`HasPosition=true`): monitor con `DeviceName == config.Monitor`, altrimenti
  primario, altrimenti il primo; `Width=max(config.Width,140)`, `Height=max(config.Height,70)`;
  DPI finestra; posizione in pixel fisici `x = clamp(wa.X + OffsetX, wa.X, max(wa.X, wa.X +
  wa.Width − pw))` e analogo per y (`pw`,`ph` = dimensione DIP × DPI, arrotondata per eccesso);
  `SetWindowPos` senza attivazione.
- **Salvataggio posizione**: monitor corrente (`DeviceName`), `OffsetX = window.Left −
  wa.X`, `OffsetY = window.Top − wa.Y` (pixel fisici), `Width/Height` in DIP, `HasPosition =
  true`; salvataggio ritardato 700 ms su `LocationChanged`, immediato su fine resize/chiusura/
  uscita.
- **Trascinamento/ridimensionamento**: tasto sinistro sulla radice: se il punto è entro 7 px
  da un bordo/angolo avvia il resize manuale (quattro direzioni, min `140×70` DIP scalati per
  DPI); altrimenti `DragMove`; a fine gesto salva posizione. `Locked=true` disabilita tutto.
  `ClampToScreen` riporta la finestra nell'area di lavoro.
- **Win+D (`KeepOnDesktop`)**: `GWLP_HWNDPARENT` = finestra shell desktop (`Progman` o il
  `WorkerW` che ospita `SHELLDLL_DefView`); `WM_SYSCOMMAND` con `SC_MINIMIZE` ignorato;
  watchdog ogni 3 s che riapplica l'owner se perso. Spegnendo l'opzione l'owner torna nullo.
- **HUD (`ClickThrough`)**: `WS_EX_TRANSPARENT` e `WM_NCHITTEST → −1`; menu contestuale non
  mostrato; il tray resta accessibile; attivabile per-widget da menu/Hub o per tutti da
  hotkey/tray.
- **Fit** (MUST):
  - Larghezza interna: `Host.ActualWidth` se >10, altrimenti `config.Width − 26`; altezza
    interna = `ActualHeight − 22` (padding 20 + bordo 2); disponibile = altezza interna − 4.
  - Misura naturale con `fit=1`, `extra=0`.
  - Se `naturale > disponibile + 0.5`: `fit = clamp(disponibile / naturale, 0.2, 1)`; fino a
    4 passi: si crea una vista con il `fit` corrente, si misura; se entra (`≤ disponibile+0.5`)
    la si adotta e, se lo spazio residuo ≤1 px, si stop; altrimenti `fit = min(1, fit ×
    disponibile / h)`; se non entra si scarta e `fit = max(0.2, fit × disponibile / h)`. Se
    nessuna entra si usa l'ultima vista con `fitsFit` (0.2). `fit` finale memorizzato.
  - Altrimenti `fit=1`; `libero = disponibile − naturale`; se `GraphCount > 0` e `libero > 0.5`,
    stima lineare dell'altezza extra per grafico: `p1 = libero / GraphCount`; si misurano due
    sonde con extra `p1` e `2×p1`; `k = (g2 − g1) / p1`; `per = k > 0.05 ? max(0, (libero −
    g1 + k×p1)/k) : 0`; se `per > 0` si usa la vista con extra `per`, altrimenti quella
    naturale.
  - `grow=true` (solo su modifica configurazione): se `naturale > disponibile + 0.5` e
    (`naturale > precedente + 0.5` oppure `fit ≥ 0.999`), `Height = max(70, min(FitHeightFrom(naturale),
    RoomBelow()))`, layout, ricalcolo disponibile. `FitHeightFrom(n) = n + 28` (padding 20 +
    bordo 2 + 6), limitato a `workArea.Height − 40`. `RoomBelow = max(70, (workArea.Bottom −
    window.Top) / dpi)`.
  - `Adatta` (menu/Hub): `Height = max(70, FitHeightFrom(naturale))`, clamp a schermo, rebuild,
    salva.
  - Resize: debounce 140 ms → rebuild senza crescere (`grow=false`).
  - `Bind` non deve ridurre l'altezza naturale; la vista può ricostruirsi (per resize/cambio
    struttura) ma conserva le serie.
- **Rendering**: `SoftwareRender` (default `true`) → `RenderMode.SoftwareOnly` a livello di
  processo; modifica immediata da menu/Hub con salvataggio nella configurazione del widget.

### 4.10 Motore grafico (`Sparkline`)

- Serie: campione `(TimestampUtc, A, B)`; `B=NaN` = nessun secondario. `Push` ignora timestamp
  non strettamente crescente; `A` non finito → 0. Capacità 1200.
- Finestra: campioni con timestamp ≥ `ultimo − WindowSeconds` (inclusivo); se `WindowSeconds`
  ≤0 o non finito → tutti; cap ~10 anni. Se nessun campione visibile o serie vuota: nessun
  disegno.
- Scala: `vmax = VMax > 0 ? VMax : maxVisibile × 1.15`; se non finito o ≤0 → 1; `maxVisibile`
  = massimo fra A e B (B non NaN) nella finestra, minimo 0. `y = h − clamp(v/vmax,0,1)×(h−2)
  − 1`.
- Stili:
  - `Area`: linea spezzata A + riempimento fino al bordo inferiore con gradiente verticale:
    alpha `0x5E` in alto → `0x14` a 0.75 → `0x00` in basso; tratto 1.4 px, join round, cap
    flat; area disegnata solo se il pennello A è un `SolidColorBrush`.
  - `Line`: sola linea A (1.4 px).
  - `Step`: per ogni campione successivo, segmento orizzontale al livello precedente e poi
    verticale al nuovo livello (scalini reali).
  - `Bars`: fino a 60 barre; ogni barra raggruppa i campioni della finestra in bucket uguali
    prendendo il **massimo** di A (e B); altezza `max(1, clamp(val/vmax,0,1)×(h−2))`; raggio
    `min(min(bw,bh)/2, 4)`; colore alpha `0xCC`; barra singola larga max 10 (duale) / 28
    (singola); duale: due barre affiancate per bucket (larghezza `inner = slot×0.78`, gap
    `min(3, inner×0.12)`, `bw = max(1,(inner−gap)/2)`).
  - Duale (`B` presente e pennello B non trasparente): seconda linea/barra con B; per A e B si
    usa lo stesso `vmax`.
  - Un solo campione (stili non Bars): ellisse A di raggio 1.6 al centro orizzontale.
- Baseline: linea 1 px a `y = h−0.5` se `ShowBaseline` (default true).
- Dissolvenza laterale: maschera di opacità orizzontale `0 → 0xB0` (7%) `→ 0xFF` (20%) → `0xFF`
  (80%) `→ 0xB0` (93%) `→ 0` (100%). Applicata a linea/area e barre; non alle etichette del
  grafico DeepSeek (che stanno fuori).
- Le penne/gradienti possono essere in cache; nessuna allocazione per frame oltre il
  necessario (SHOULD).

### 4.11 Formati, palette e soglie

**`Formats`** (cultura corrente; esempi su it-IT):

| Funzione | Regola | Esempio |
|---|---|---|
| `Rate(B/s)` | <0/non finito → 0; ≥2³⁰ → `{v/2³⁰:0.0} GB/s`; ≥2²⁰ → `0.0 MB/s`; ≥1024 → `0 KB/s`; else `0 B/s` | `1,0 MB/s`, `1,0 GB/s`, `0 B/s` |
| `LinkRate(bit/s)` | ≤0/non finito → `n/d`; ≥10⁹ → `0.# Gbps`; ≥10⁶ → `0 Mbps`; else `0 Kbps` | `1 Gbps`, `n/d` |
| `Memory(used,total)` | `{used:0.0}/{total:0.0} GB` | `22,0/64,0 GB` |
| `Percent(v,dec)` | dec 0 → `0%`; altrimenti `0.0…%` | `42%`, `12,5%` |
| `Temperature(c)` | `{c:0.0} °C` | `55,0 °C` |
| `Gigahertz(mhz)` | `{mhz/1000:0.00} GHz` | `4,20 GHz` |
| `Watts(w)` | `{w:0} W` | `93 W` |
| `Money(v)` | `{v:0.00} $` (cultura corrente) | `12,50 $` |
| `Tokens(v)` | ≥10⁹ `0.00 G`; ≥10⁶ `0.0 M`; ≥10³ `0.0 K`; else `0` | `1,2 M` |
| `CompactTokens(v)` | ≥10⁹ `0.#G`; ≥10⁶ `0.#M`; ≥10³ `0.#K`; else `0` | `8,5M` |
| `ChartLabel(v)` | ≥10⁹ `0.#G`; ≥100×10⁶ `0M`; ≥10⁶ `0.#M`; ≥10³ `0.#K`; else `0` | `8M`, `3,1M` |
| `CurrencyMoney(v, cur)` | simbolo: `CNY→¥`, `USD→$`, `EUR→€`, altro `"{cur} "` (vuoto → `$`), poi `0.00` | `¥0,00`, `12,50 $` |

**Palette**:

| Token | Dark (ARGB) | Light (ARGB) |
|---|---|---|
| Panel | `#FF181818` | `#FFFAFAFA` |
| PanelBorder | `#24FFFFFF` | `#1F000000` |
| Card | `#1EFFFFFF` | `#14000000` |
| Text | `#F2FFFFFF` | `#E6000000` |
| TextDim | `#A6FFFFFF` | `#99000000` |
| Track | `#2EFFFFFF` | `#22000000` |
| NetDown | `#FF4CC2FF` | `#FF0A84FF` |
| NetUp | `#FF6CCB5F` | `#FF28A745` |
| Cpu | `#FFA78BFA` | `#FF6B4AE8` |
| Gpu | `#FFFFB84D` | `#FFD17A00` |
| GpuAlt | `#FF8FA6C6` | `#FF5B7294` |
| Ram | `#FF4FD1C5` | `#FF008F86` |
| Watt | `#FFFF8A65` | `#FFE05A1E` |
| Ok | `#FF5CD66E` | `#FF1E9E4A` |
| Warn | `#FFFFC107` | `#FFC08A00` |
| Bad | `#FFFF5B5B` | `#FFD32F2F` |

- **Swatch** (8): Blu `#4CC2FF`, Verde `#5CD66E`, Ambra `#FFB84D`, Rosso `#FF5B5B`, Viola
  `#A78BFA`, Turchese `#4FD1C5`, Rosa `#FF7AC6`, Grigio `#B0B6BF`.
- **Accent** UI: dark `#4CC2FF`, light `#0A84FF`. **DeepSeek**: accent `#4D6BFE` (testo light
  `#3B55D9`), hit `#30C47A` (light `#1B8A53`), out `#A855F7` (light `#7E3BD1`).
- **Tema `System`**: legge `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\
  SystemUsesLightTheme` (`1` → chiaro), errore → scuro.
- **Soglie**: vedi §4.1 (temperatura 60/80; percentuali 60/85). Per `net`/`disk` il colore
  "automatico" non è a soglia, ma la tinta fissa della palette.
- **Glyph MDL2**: elementi `net \uE968`, `cpu \uE950`, `gpu \uE7FC`, `ram \uE964`, `disk
  \uEDA2`, `ai \uE945`, `ds \uE9D2`; dettagli `\uE946`; refresh `\uE72C`; denaro `\uE8C7`;
  sole `\uE706`; calendario `\uE787`; trend `\uE9D2`; modello `\uE945`; titolo pannello
  `\uE945`.

---

## 5. Sensori

### 5.1 Servizio (`SensorService`)

- **Unico punto di campionamento**: un thread dedicato (`HWWidget.Sensors`), mai il thread UI.
  Crea le risorse native all'avvio del thread e le libera all'uscita (PDH, NVML).
- **Snapshot**: `SensorSnapshot(CapturedUtc, Cpu, Gpu, Ram, Disk, Network, Ai)` immutabile;
  `CapturedUtc` UTC strettamente crescente (se `now ≤ ultimo`, `+1 tick`). `Current` è l'ultimo
  pubblicato; `SnapshotUpdated` è sollevato **sul thread sampler** dopo ogni tick o update AI.
  La UI fa dispatch.
- **Intervalli**: `SetInterval(widgetId, secondi)` clampato `[0.25, 10]`; il tick usa il
  **minimo** fra i widget registrati (solo finestre visibili). `RemoveWidget` deregistra.
  Senza widget registrati il thread dorme su un evento (nessun busy-wait, nessun tick);
  `SetDetails` con maschera diversa forza un tick immediato anche senza widget.
- **Dettagli**: `SetDetails(DetailKind mask)` (unione dei popup aperti): `CpuCores`, `GpuEngines`,
  `Volumes`, `Network`. I sampler pesanti si aprono solo se richiesti e vengono azzerati
  (`Reset`) quando non più richiesti; i campi relativi restano liste vuote.
- **Errori**: ogni sampler è in `try/catch`; un errore produce `Empty`/lista vuota, mai un
  crash. Un errore imprevisto nel loop termina il thread sampler ma non abbatte il processo:
  l'ultimo snapshot resta disponibile e leggibile.
- **AI**: `UpdateAi(ai)` sostituisce atomicamente lo snapshot AI, incrementa la revisione e
  sveglia il thread; viene pubblicato **subito** un nuovo `SensorSnapshot` (stessi valori
  sensori, `CapturedUtc` nuovo, `Ai` aggiornato). Se un tick è in corso, l'AI entra nello
  snapshot del tick se questo non l'ha ancora letta; altrimenti viene pubblicata in uno
  snapshot AI-only immediatamente successivo.
- **Start/Stop/Dispose**: idempotenti; `Stop`/`Dispose` attendono l'uscita del thread (join
  fino a 5 s); `Dispose` definitivo (dopo, `Start` lancia `ObjectDisposedException`); dopo
  Stop non vengono pubblicati snapshot. `Stop` seguito da `Start` ricrea le risorse native ma
  **conserva l'ultimo `AiSnapshot`** ricevuto (stesso riferimento, ripubblicato al riavvio).
- **Frequenza**: `MinIntervalSeconds=0.25`, `MaxIntervalSeconds=10`; il loop calcola la
  scadenza dal tick precedente e usa attese a timeout; `SetInterval`/`RemoveWidget`/
  `SetDetails`/`UpdateAi` svegliano il thread.

### 5.2 Fonti e fallback

| Sensore | Fonte esatta | Dettagli / fallback |
|---|---|---|
| **CPU utilizzo** | `kernel32!GetSystemTimes` (delta idle/kernel/user) | Primo campione: usage = 0 (baseline). `total = kernel + user` (kernel include idle); `usage = clamp((total − idle) × 100 / total, 0, 100)`. Delta negativi ignorati (valori precedenti). |
| **CPU nome** | Registro `HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0` valore `ProcessorNameString` | `\0` → spazio, trim; fallback `"CPU"`. |
| **CPU clock nominale/max** | Stesso registro: `~MHz`, poi `MaxClockSpeed` | Accettato `[50, 20000]`; altrimenti `MaxMhz` da `CallNtPowerInformation`; altrimenti `1000`. |
| **CPU clock corrente** | `powrprof!CallNtPowerInformation(ProcessorInformation=11)` su un buffer di `ProcessorCount` struct da 24 byte; media dei `CurrentMhz > 0` | Accettato `[50, 20000]`; se non valido → clock registro → `MaxMhz`. Buffer non allocabile: nessun errore, fallback. |
| **CPU core** (solo `CpuCores`) | PDH `\Processor Information(*)\% Processor Time`; fallback `\Processor(*)\% Processor Time` | Query aperta al primo uso; `PdhAddEnglishCounterW` + `PdhCollectQueryData`; righe wildcard via `PdhGetFormattedCounterArrayW`; esclude `_Total`; instance `"<gruppo>,<indice>"` (o solo indice); valore clamp `[0,100]`; ordina per gruppo, indice; nome `G<g> Core <i>` se esiste gruppo >0, altrimenti `Core <i>`. Lista vuota se query/valori non disponibili. `Reset()` chiude la query. |
| **RAM** | `kernel32!GlobalMemoryStatusEx` | `total = TotalPhys/2³⁰` GiB; `used = (TotalPhys − AvailPhys)/2³⁰`; `usage = clamp(used×100/total, 0, 100)`; `TotalPhys == 0` o errore → `RamMetrics.Empty` con `SpeedText`. **Nessun WMI.** |
| **RAM velocità** | `kernel32!GetSystemFirmwareTable('RSMB', 0)` (RawSMBIOSData) letto una volta; strutture SMBIOS tipo 17 (Memory Device), max tabella 16 MB | Per ogni modulo: prima `ConfiguredMemoryClockSpeed` (WORD a offset `0x20`, richiede `formattedLength ≥ 0x22`), poi `Speed` (WORD a `0x15`, richiede `formattedLength ≥ 0x17`); ignora `0` e `0xFFFF`; min/max fra moduli: `"{max} MT/s"` se uguali, altrimenti `"{min}–{max} MT/s"`. Tabella assente/nessun modulo → `""` (mostrato come `n/d` nel popup e omesso nelle righe; in `ram` tile/secondarie rimane vuoto). |
| **Disco** | PDH `\PhysicalDisk(_Total)\Disk Read Bytes/sec` e `\PhysicalDisk(_Total)\Disk Write Bytes/sec` | Query aperta in costruzione; `Available` = query aperta; valore non finito o ≤0 → 0; errore → mantiene/0. **Volumi** (solo `Volumes`): `DriveInfo.GetDrives()`, solo `IsReady` e `DriveType.Fixed`; `Name` senza `\` finale (es. `C:`), `TotalSize`/`AvailableFreeSpace` in GiB; ordina per nome; **cache 5 s**; errore su un volume → salta; senza dettaglio ritorna lista vuota senza toccare `DriveInfo`. |
| **Rete** | `iphlpapi!GetIfTable2` / `FreeMibTable`; lettura a offset fissi di `MIB_IF_ROW2` (1352 byte su x64) | Filtri: `OperStatus == 1` (Up), `MediaConnectState == 1`, `Type != 24` (loopback), `TunnelType == 0`, alias non contenente `Bluetooth`, non filter driver (alias/desc contains: `WFP`, `LightWeight Filter`, `QoS Packet Scheduler`, `Filter Driver`). `Physical` = non virtuale (alias/desc non contiene: `Hyper-V`, `Virtual`, `VMware`, `VirtualBox`, `Npcap`, `Loopback`, `Tailscale`, `WireGuard`, `ZeroTier`, `Wintun`, `TAP-`, `VPN`). Rate: `(Rx−prevRx)/dt`, `(Tx−prevTx)/dt` da `InOctets`/`OutOctets` (64 bit); prima lettura baseline (rate 0); raffiche con `dt < 0.15 s`: nessun nuovo rate, si aggiorna solo la lista interfacce. Selezione: se esistono NIC fisiche, considera solo quelle; sceglie il massimo `down+up`; se il massimo è 0 sceglie il link dichiarato più veloce (`ReceiveLinkSpeed`); **sticky**: se la NIC scelta esiste ancora e la nuova migliore ha traffico `< 256 KiB/s`, resta la scelta precedente. Nome = alias se non vuoto, altrimenti descrizione, altrimenti `n/d`; link = `ReceiveLinkSpeed`. Lista interfacce (solo `Network`): tutte le righe filtrate (anche virtuali) con alias, descrizione, link, `IsPhysical`. |
| **GPU** | NVML caricata con `NativeLibrary.TryLoad` **solo** da percorsi assoluti: `%SystemRoot%\System32\nvml.dll`, poi `%ProgramFiles%\NVIDIA Corporation\NVSMI\nvml.dll` | Export richiesti (tutti obbligatori): `nvmlInit_v2`, `nvmlShutdown`, `nvmlDeviceGetCount_v2`, `nvmlDeviceGetHandleByIndex_v2`, `nvmlDeviceGetName`, `nvmlDeviceGetUtilizationRates`, `nvmlDeviceGetMemoryInfo`, `nvmlDeviceGetPowerUsage`, `nvmlDeviceGetEnforcedPowerLimit`, `nvmlDeviceGetTemperature`, `nvmlDeviceGetClockInfo`. Device **0**. Nome buffer 96 byte ASCII, fallback `"GPU"`; `DeviceCount` = conteggio reale. Metriche: utilizzo GPU e memoria %, VRAM used/total GiB, potenza mW→W, limite mW→W (0 se errato), temperatura sensore 0, clock tipo 0. Errori di lettura mantengono i valori precedenti. Se NVML/init/count/handle/export mancano → `GpuMetrics.Empty` (Available=false), nessuna eccezione. |
| **GPU engine** (solo `GpuEngines`, e solo se GPU disponibile) | PDH `\GPU Engine(*)\Utilization Percentage` | Instance: cerca `engtype_<tipo>`; l'indice è l'ultimo intero dopo spazio o `_`; tipo filtrato a lettere/cifre, lowercase. Somma per `(tipo, indice)`, clamp `[0,100]`; nome `{Friendly(tipo)} {indice}` (o solo `{Friendly}` senza indice); `Friendly`: `3d→3D`, `compute→Compute`, `copy→Copy`, `videodecode→Video Decode`, `videoencode→Video Encode`, `videoprocessing→Video Processing`, `videojpeg→Video JPEG`, `videocodec→Video Codec`, `security→Security`, `timer→Timer`, `highprioritycompute→High Priority Compute`, `highpriority3d→High Priority 3D`, `legacyoverlay→Legacy Overlay`, `ofa→OFA`, `vr→VR`, altro invariato. Ordinamento: `3D, Compute, Copy, High Priority Compute, High Priority 3D, Video Decode, Video Encode, Video Processing, Video JPEG, Video Codec, Security, Timer, OFA, VR, Legacy Overlay`, altri in coda (ordine alfabetico case-insensitive). Query chiusa da `Reset()`. |

**PDH** (comune): contatori **inglesi** (`PdhAddEnglishCounterW`) per indipendenza dalla lingua
di Windows; formato `PDH_FMT_DOUBLE`; prima `PdhCollectQueryData` all'apertura; valori non
pronti/non finiti scartati; buffer wildcard liberato sempre; query chiusa in modo idempotente.

**Note di compatibilità**: nessun WMI/COM; NVML mai risolta per nome; `GetIfTable2` e PDH sono
read-only; `CallNtPowerInformation`/`GetSystemFirmwareTable`/`GetSystemTimes`/
`GlobalMemoryStatusEx` sono chiamate kernel lette senza privilegi elevati.

---

## 6. AI e DeepSeek

### 6.1 Endpoint e header (fissi, MUST)

| Servizio | Metodo/URL | Header | Host consentito |
|---|---|---|---|
| DeepSeek saldo | `GET https://api.deepseek.com/user/balance` | `Authorization: Bearer <DeepSeekApiKey>` | `api.deepseek.com` |
| DeepSeek amount | `GET https://platform.deepseek.com/api/v0/usage/amount?month=<M>&year=<Y>` | `Authorization: Bearer <DeepSeekUsageToken>`, `x-app-version: 1.0.0` | `platform.deepseek.com` |
| DeepSeek cost | `GET https://platform.deepseek.com/api/v0/usage/cost?month=<M>&year=<Y>` | idem | `platform.deepseek.com` |
| OpenAI costi | `GET https://api.openai.com/v1/organization/costs?start_time=<unix>&end_time=<unix>&bucket_width=1d&limit=31[&page=<urlencoded>]` | `Authorization: Bearer <OpenAiAdminKey>` | `api.openai.com` |
| Anthropic costi | `GET https://api.anthropic.com/v1/organizations/cost_report?starting_at=<yyyy-MM-ddT00:00:00Z>&bucket_width=1d&limit=31[&page=<urlencoded>]` | `x-api-key: <AnthropicAdminKey>`, `anthropic-version: 2023-06-01` | `api.anthropic.com` |

- `<M>`, `<Y>`: mese e anno **locali** correnti (dal clock locale). OpenAI/Anthropic: mese di
  calendario **UTC** (`start_time` = primo del mese 00:00:00 UTC; `end_time` = adesso) e
  settimana = ultimi 7 giorni UTC (da `oggi−6` a `oggi`, oggi incluso).
- **Nessuna chiamata** se non ci sono segreti per quel provider; DeepSeek: se nessun segreto
  DeepSeek, nessuna chiamata; OpenAI/Anthropic solo con la rispettiva chiave.
- `User-Agent`: `HWWidgetNext/2.0` su tutte le richieste (header di default del client).

### 6.2 Politica HTTP (obbligatoria per tutte le chiamate AI)

- Solo HTTPS assoluto; host esattamente nella allowlist del servizio; niente userinfo, porta
  esplicita (solo 443 di default), frammento. `EnsureEndpoint` verifica a ogni richiesta.
- `AllowAutoRedirect=false`, `UseCookies=false`, `AutomaticDecompression=None`,
  `ConnectTimeout=8 s`, `PooledConnectionLifetime=5 min`, `MaxConnectionsPerServer=4`.
- Timeout **totale** 20 s per richiesta (header + lettura corpo) tramite `CancellationTokenSource`
  collegato; il timeout di `HttpClient` da solo non basta con `ResponseHeadersRead`.
- Risposta: solo 2xx; **3xx = errore** `"redirect non consentito (HTTP <code>)"`, nessun
  secondo invio; 401/403 → messaggio "non valida o non autorizzata" specifico del provider;
  429 → `"troppe richieste (HTTP 429)"`; 404 → `"endpoint non trovato (HTTP 404)"`; altri →
  `"HTTP <code>"`. Corpo letto in streaming con tetto **4 MB** (controlla `Content-Length` se
  presente e poi i byte letti); oltre → `"risposta oltre il limite di 4 MB"`. Errori rete/IO
  → `"errore di rete"`; endpoint non consentito → `"endpoint non consentito"`; altro →
  `"errore imprevisto"`; annullato → `"richiesta annullata"`; timeout → `"timeout della
  richiesta (20 s)"`. **Mai** corpi, header o token nei messaggi, log o eccezioni utente.
- Header di autenticazione costruiti per singola richiesta, mai default del client; nessun
  header di autenticazione inviato ad altri host (reso impossibile da redirect disabilitati).
- TLS: validazione di sistema, nessun bypass/callback, nessun pinning.

### 6.3 DeepSeek — saldo ufficiale

Risposta attesa: oggetto JSON con `balance_infos` array non vuoto; si usa il **primo**
elemento. Campi richiesti: `total_balance` numero (o stringa numerica) finito; `currency`
stringa di 3 lettere → uppercase (se mancante/non valida → errore "saldo non leggibile
(valuta mancante)"). Opzionali: `topped_up_balance` (numero/stringa finita); `is_available`
booleano: prima sulla radice, poi su `balance_infos[0]`, altrimenti `false`.

- `Balance = CurrencyMoney(total, currency)`; `BalanceValue = total`; `Currency = currency`;
  `Available` come sopra; `Spent = CurrencyMoney(max(0, topped_up_balance − total), currency)`
  se `topped_up_balance` è presente, altrimenti `""`.
- Qualsiasi struttura non conforme (radice non oggetto, array vuoto, primo elemento non
  oggetto, `total_balance` mancante/non numerico/non finito, valuta mancante) → saldo non
  valido; **fail-closed**: non popola valori parziali e restituisce `"saldo non leggibile"`.
- In caso di errore HTTP: `AiHttp.Describe`; 401/403 → `"API key DeepSeek non valida o non
  autorizzata"`. Lo stato del problema è `"DeepSeek " + errore` se l'errore inizia con `saldo`
  (es. `"DeepSeek saldo non leggibile"`), altrimenti `"DeepSeek saldo: " + errore`.

### 6.4 DeepSeek — uso/costi (API interne, token di sessione)

**Contratto fail-closed** (MUST): l'uso è valido solo se **entrambe** le risposte (amount e
cost) sono HTTP 2xx, JSON valido, radice oggetto, `code` **numerico** presente e esattamente
`0`, `data` oggetto, `data.biz_data` presente e della forma attesa, e almeno un dato di uso
e/o costo valido. Se `code != 0`: se `msg` (o `error.message`) contiene indicatori di auth
(`invalid token`, `authorization failed`, `token expired`, `token invalid`, `invalid_token`,
`unauthorized`, `not login`, `login required`, `未登录`, `无效`) → messaggio token non valido;
altrimenti `"errore della piattaforma DeepSeek (codice N)"`. Errori di formato:
`"risposta di uso non valida (<dettaglio>)"` / `"risposta dei costi non valida (<dettaglio>)"`.

**Forma `amount` — `data.biz_data` oggetto**:

```json
{ "total": [ { "model": "deepseek-chat",
               "usage": [ { "type": "PROMPT_CACHE_HIT_TOKEN", "amount": 123 } ] } ],
  "days":  [ { "date": "2026-09-12",
               "data": [ { "model": "deepseek-chat", "usage": [ ... ] } ] } ] }
```

- `total` e/o `days` presenti, ciascuno array (almeno uno); ogni voce modello è oggetto con
  `model` stringa non vuota e `usage` array; ogni voce usage è oggetto con `type` stringa e
  `amount` numero/stringa numerica finita `≥0`.
- Tipi riconosciuti: `REQUEST` → richieste; `PROMPT_CACHE_HIT_TOKEN` → hit; `PROMPT_CACHE_MISS_TOKEN`
  → miss; `RESPONSE_TOKEN` → out; `PROMPT_TOKEN` → riconosciuto ma **non** conteggiato nei
  token (evita doppi conteggi). Altri tipi: ignorati.
- Deve esistere almeno un valore di uso riconosciuto (anche 0) in `total` o `days`.
- `days`: ogni voce oggetto con `date` stringa `yyyy-MM-dd` (o data parsabile in cultura
  invariante) e `data` array di voci modello valide; ogni giorno/voce deve essere valido.
- `Tokens = hit + miss + out`.

**Forma `cost` — `data.biz_data` array non vuoto di blocchi valuta**:

```json
[ { "currency": "CNY",
    "total": [ { "model": "deepseek-chat",
                 "usage": [ { "type": "RESPONSE_TOKEN", "amount": 0.42 } ] } ],
    "days":  [ { "date": "2026-09-12", "data": [ ... ] } ] } ]
```

- Si sceglie il blocco con `currency` uguale alla valuta del saldo (se nota), altrimenti il
  primo blocco. `total`/`days` almeno uno, array; stesse regole di struttura di amount.
- Nei costi, ogni voce usage con `type != "REQUEST"` somma `amount` a `Cost` e marca
  `AnyCost = true` (**anche se 0**); `REQUEST` non è un costo. Deve esistere almeno una voce
  di costo (`type != REQUEST`) nei blocchi.
- La valuta mostrata è la valuta del saldo, se presente; altrimenti `currency` del blocco
  scelto.

**Costruzione del risultato** (`TryParseUsage`):

1. `models`: somme per `model` da `amount.total` (hit, miss, out, requests, AnyUsage); se
   nessuna voce di `amount.total` ha uso, fallback alle somme dei modelli di `amount.days`.
2. `costByModel`: somme per `model` da `cost.total`; se vuoto, fallback ai giorni di costo.
   Il costo di un modello assente dal blocco costi è `0`.
3. `Tokens = hit + miss + out`; `Cost` dal blocco costi; `Name = ShortName(key)`:
   `deepseek-chat→Chat`, `deepseek-reasoner→Reasoner`, `deepseek-v4-flash→V4 Flash`,
   `deepseek-v4-pro→V4 Pro`, altro → chiave grezza. `HitPct/MissPct/OutPct` = quota su Tokens
   (0 se Tokens=0).
4. Modelli ordinati per **Tokens decrescenti**, poi per chiave ordinale crescente.
5. `days`: unione per data di tutti i giorni di `amount` e `cost` (anche con valori 0),
   deduplicata, **ordine crescente**; `Tokens` = somma token modelli del giorno (da amount),
   `Cost` = somma costi del giorno (da cost); `Label = "{g}/{m}"` (invariante, es. `12/9`).
6. `MonthValue` = somma dei `Cost` dei modelli elencati (non dei giorni); `MonthCost =
   CurrencyMoney(MonthValue, currency)`.
7. `TodayValue`/`TodayCost`: giorno dei `days` uguale alla **data locale** corrente; se presente
   → costo del giorno (anche 0) con `CurrencyMoney`; se assente → `TodayValue=0`, `TodayCost=""`.
8. `UsageOk=true` solo a fine parsing riuscito; in caso di errore `UsageOk=false`, nessuna
   lista/modello popolato con dati parziali (il chiamante non mostra dati incoerenti).

**Verifica manuale del token** (`VerifyAsync`):

- Precheck: token non vuoto; `NormalizeToken`; se API key presente e token == API key
  (confronto ordinale esatto) → rifiuto **senza inviare nulla**; token di lunghezza `< 40` →
  rifiuto; caratteri devono essere tutti in `0x21..0x7E` (niente spazi/controlli) → altrimenti
  rifiuto. Messaggi esatti: `"token di utilizzo mancante: incolla il token di sessione di
  platform.deepseek.com."`; `"il token di utilizzo coincide con la API key: serve il token di
  sessione di platform.deepseek.com, non la API key."`; `"token di utilizzo troppo corto (N
  caratteri): ne servono almeno 40."`; `"token di utilizzo non valido: contiene caratteri non
  ammessi."`.
- Se c'è la API key, legge prima il saldo (best effort: decide valuta/formattazione, non
  l'esito); poi `amount` e poi `cost`; verifica entrambi con lo stesso contratto (2xx +
  validazione + parse). `Ok=true` solo se l'uso è valido. Messaggio di successo `"token di
  utilizzo verificato."`; se token `< 80` caratteri aggiunge `" Il token è più corto del
  consueto, ma l'API lo ha accettato."`; se il saldo è fallito aggiunge `" Saldo non letto:
  <errore>."` e imposta `usage.Status` al problema saldo. 401/403 uso → `"token di utilizzo
  non valido o scaduto: riprendilo da platform.deepseek.com."`; 401/403 saldo → `"API key
  DeepSeek non valida o non autorizzata"`. `VerifyAsync` non lancia mai: restituisce
  `DeepSeekVerification(Ok, Message, Usage)`; annullato → `"verifica annullata"`; imprevisto
  → `"verifica non riuscita per un errore imprevisto"`.
- L'Hub salva il token solo dopo `Ok=true` (insieme alla eventuale API key digitata). Un
  campo vuoto nell'Hub significa "mantieni il valore salvato".

**Stato `DeepSeekUsage`**: `Balance`, `Currency`, `Spent`, `BalanceValue`, `Available`,
`TodayCost`, `MonthCost`, `TodayValue`, `MonthValue`, `Models`, `Days`, `Status`, `FetchedUtc`,
`UsageOk`, `HasUsage = Models.Count > 0 || Days.Count > 0`. In `FetchAsync` (non verifica):
se manca API key aggiunge `"DeepSeek saldo: serve la API key per il saldo"`; se manca token
aggiunge `"DeepSeek uso: serve il token di utilizzo (platform.deepseek.com) per token, richieste
e spesa"`; se token == API key rifiuta **entrambe** le chiamate con `"DeepSeek uso: il token
di utilizzo coincide con la API key: ..."`; problemi uniti con `" · "`.

### 6.5 OpenAI e Anthropic — costi

- **OpenAI**: `from` = primo del mese UTC 00:00:00 (unix secondi), `to` = adesso; parametri
  `start_time`, `end_time`, `bucket_width=1d`, `limit=31`, `page` opzionale URL-encoded.
- **Anthropic**: `starting_at` = primo del mese UTC in `yyyy-MM-dd'T'00:00:00'Z'`;
  `bucket_width=1d`, `limit=31`, `page` opzionale; header `x-api-key` + `anthropic-version:
  2023-06-01` (mai `Authorization`).
- **Paginazione** (`CostReportFetcher`): massimo **10 pagine**; `limit=31`; `page` assente alla
  prima richiesta; ogni pagina è un oggetto con `data` array, `has_more` (true solo se booleano
  `true`), `next_page` stringa non vuota. Si accumula e si deduplica per giorno; si ignorano
  date fuori `[min(inizio mese, inizio settimana), oggi]`, importi non finiti/negativi/non
  parsabili, bucket senza data o senza risultati validi. Si interrompe con problema in Status:
  errore HTTP/parse; `has_more` senza `next_page` → `"risultato troncato (cursore di
  paginazione mancante)"`; `has_more` alla decima pagina → `"risultato troncato (limite di 10
  pagine)"`; cursore ripetuto → `"risultato troncato (cursore di paginazione ripetuto)"`;
  annullato → `"richiesta annullata"`; timeout/errore rete come §6.2. I problemi sono
  deduplicati e uniti con `"; "`, prefissati `"OpenAI: "` / `"Anthropic: "`.
- **Parser pagina**:
  - data bucket: OpenAI `start_time` (unix secondi numero/stringa, o data testuale), fallback
    `starting_at`; Anthropic `starting_at` (RFC3339/ISO o `yyyy-MM-dd`), fallback `start_time`.
    Date normalizzate a data **UTC**.
  - `results`: array; ogni risultato oggetto con `amount`: numero, stringa numerica oppure
    oggetto `{ "value": ... }`; scarta importi non finiti, `<0`, `>1e15`, o non parsabili;
    somma per bucket/giorno; bucket con 0 risultati validi ignorati.
  - Pagina valida anche se vuota (data array); errore se radice non oggetto, `data` mancante o
    non array, JSON non valido.
- **Aggregazione**: `Month` = somma giorni `[inizio mese UTC, oggi UTC]`; `Week` = somma giorni
  `[oggi−6, oggi]` UTC. Se almeno una pagina è stata letta e ci sono importi validi, i dati
  parziali vengono mostrati anche in presenza di problemi/troncamento (lo Status li segnala).
  Se nessun dato: `MonthText/WeekText` vuoti e `HasData=false`.
- **Formattazione**: `Formats.Money` = `{v:0.00} $` (sempre simbolo `$`, cultura corrente).
- Messaggi: 401/403 → `"chiave OpenAI non valida o non autorizzata"` / `"chiave Anthropic non
  valida o non autorizzata"`. Firma del client OpenAI/Anthropic: un `HttpClient` condiviso da
  `NetworkPolicy.CreateClient` (nessun redirect, timeout 20 s).
- **Snapshot**: `OpenAiWeek`, `OpenAiMonth`, `OpenAiWeekValue`, `OpenAiMonthValue`,
  `AnthropicWeek`, `AnthropicMonth`, `AnthropicWeekValue`, `AnthropicMonthValue` (campi valorizzati
  solo se il provider è stato letto con successo/parzialmente con dati).

### 6.6 Log CLI locali (Codex / Claude)

`LocalCliTokenScanner` (nessuna chiave, nessuna rete; sola lettura; solo aggregati numerici):

- **Profili**: directory profilo utente (`%USERPROFILE%`) o iniettata dai test.
- **Codex**: `~/.codex/sessions/**/*.jsonl`. Per ogni file: legge solo la **coda** (ultimi
  2 MB; se inizia a metà riga scarta la prima riga parziale). Considera le righe contenenti
  `"token_count"`; oggetto JSON con `payload` oggetto; se `payload.type` è presente deve
  essere esattamente `"token_count"`; `payload.info.total_token_usage.total_tokens` numero
  finito `≥0`; vale **l'ultimo** valore trovato nel file (totale cumulativo della sessione).
  `CodexTotal` = somma dei valori per file; `CodexWeek` = somma dei file con
  `LastWriteTimeUtc ≥ adesso−7 giorni`.
- **Claude**: `~/.claude/projects/**/*.jsonl`, solo file modificati negli ultimi **30 giorni**.
  Righe contenenti `"usage"`; oggetto con `message` oggetto; è assistant se `message.role` è
  stringa `"assistant"` (case-insensitive), altrimenti se `message.role` manca e `root.type`
  è `"assistant"`; `message.usage` oggetto; somma dei campi numerici positivi
  `input_tokens`, `output_tokens`, `cache_creation_input_tokens`, `cache_read_input_tokens`;
  `ClaudeTotal` = somma dei file.
- **Limiti**: max **3000 file per radice**, profondità max **6**, solo `.jsonl`, file non
  vuoti, nessun reparse point (symlink/junction) né su directory né su file; file ordinati per
  mtime decrescente prima del taglio; lettura con `FileShare.ReadWrite | Delete`. Cache per
  percorso (case-insensitive) + lunghezza + mtime, potatura delle voci non più viste. Errori
  per file ignorati; radice inaccessibile → 0; nessuna eccezione verso l'esterno; nessun
  contenuto di log conservato oltre ai numeri aggregati.
- **Uso**: la scansione parte sempre in `Task.Run` durante `AiService.FetchAsync`, anche senza
  segreti. `CodexTokensValue`/`ClaudeTokensValue` valorizzati solo se `>0` e finiti; stringhe
  con `Formats.Tokens` (`CodexTokens`, `ClaudeTokens`); `CodexWeekTokens` valorizzato se
  `>0`. Token totali mostrati nel blocco AI: `openai→codexTokens`, `anthropic→claudeTokens`.

### 6.7 Orchestrazione e budget

- **`AiService.FetchAsync`**: carica i segreti da `SecretStore`; se il file è illeggibile/corrotto
  usa segreti vuoti e antepone il problema (`loadError`) allo `Status`; non salva nulla; non
  lancia per errori di rete/parsing (tutto in `Status`); cancellazione → snapshot con `Status
  "aggiornamento annullato"`. Esegue in parallelo DeepSeek (se almeno un segreto DeepSeek),
  OpenAI (se chiave), Anthropic (se chiave) e scanner log; attende tutti; compone `AiSnapshot`.
- **`Status`**: parti unite con `" · "`: eventuale prefisso (`loadError`), `Deep.Status`,
  `OpenAI.Status`, `Anthropic.Status`, `"aggiornamento annullato"`. In caso di eccezione
  imprevista: snapshot di fallback con `"errore imprevisto durante l'aggiornamento"`.
- **Budget** (`aiBudgets`, USD): usati nel blocco AI solo per OpenAI/Anthropic (`Rimasto =
  max(0, budget − spesoMese)`), mostrati con `Formats.Money`; `0`/assente = non impostato → `n/d`.
  Per DeepSeek il "Rimasto" è il saldo ufficiale; il budget DeepSeek è persistito e
  modificabile ma **non** entra nel calcolo (vedi §10).
- **Refresh** (shell):
  - `NeedsAi` di un widget = `ShowAi || ShowDeepSeek`.
  - All'avvio: `MaybeRefreshAi(forceInitial=true)` se esiste almeno una finestra che necessita
    AI; all'apertura di un widget con AI idem.
  - Timer ogni **30 s**: se esiste almeno una finestra che necessita AI (anche nascosta) e
    `(adesso − ultimoRefresh) ≥ RefreshMinutes`, avvia refresh.
  - `RefreshAi()` manuale (pulsante refresh DeepSeek, Hub "Rileggi ora", salvataggio/verifica
    chiavi, cancellazione chiavi): avvia subito il refresh; **single-flight** (se già in corso
    non ne parte un altro).
  - `MaybeRefreshAi(forceInitial=false)` su cambio configurazione: throttle 3 s (e 2 s dal
    refresh precedente); non avvia se già in corso o se nessuna finestra necessita AI.
  - Dopo il fetch: `_aiLast = UtcNow`, `Sensors.UpdateAi(snapshot)` (pubblicazione immediata),
    notifica `AiUpdated` sul thread UI.
  - Ogni refresh (manuale o periodico) esegue anche la scansione dei log locali.

### 6.8 Modello `AiSnapshot`

`FetchedUtc`, `Status`, `Deep` (`DeepSeekUsage`), `DeepSeekBalance`, `DeepSeekValue`,
`DeepSeekSpent` (copia dei campi Deep per compatibilità), `OpenAiWeek/Month/Value`,
`AnthropicWeek/Month/Value`, `CodexTokens`, `ClaudeTokens`, `CodexTokensValue`,
`ClaudeTokensValue`, `CodexWeekTokens`. `AiSnapshot.Empty` = tutti i campi vuoti/zero.

### 6.9 Persistenza segreti (DPAPI) — MUST

- **Modello**: `AiSecrets` = 4 stringhe; `NormalizeSecret(raw)`: trim; vuoto → `""`; lunghezza
  `>8192` → `""`; se contiene control char o `\r`/`\n` → `""`; altrimenti trim. `NormalizeToken`:
  trim, rimozione virgolette `"`/`'` iniziali/finali; se inizia con `{`, parse JSON oggetto e
  prende `value` stringa (poi trim) se presente; poi `NormalizeSecret`. `Normalize()` normalizza
  i 4 campi. `PresenceSummary()` restituisce solo presenza (`presente`/`assente`), mai valori.
- **File**: `secrets.dat` = ASCII `HWN1` + blob DPAPI; max 64 KB in lettura; rifiuta se il file
  è un reparse point; magic errato → `"File dei segreti non riconosciuto o corrotto."`;
  decifratura/JSON falliti → `"Impossibile decifrare i segreti salvati (file corrotto o profilo
  diverso)."` / `"Contenuto dei segreti non leggibile."`; dopo la lettura i segreti vengono
  normalizzati. `Load()` restituisce vuoti in caso di errore; `TryLoad` restituisce errore
  descrittivo (senza segreti).
- **DPAPI**: `CryptProtectData`/`CryptUnprotectData` con scope **CurrentUser** (nessun flag
  `LOCAL_MACHINE`), `CRYPTPROTECT_UI_FORBIDDEN` (`0x1`), descrizione `"HW Widget Next"`,
  **entropia** = SHA-256 (32 byte) della stringa UTF-8:
  `"HWWidgetNext.Secrets.v1|" + <SID utente> + "|HW Widget Next"`,
  dove `<SID utente>` = `WindowsIdentity.GetCurrent().User.Value` (es. `S-1-5-21-…`; stringa
  vuota se non ottenibile). Output liberato con `LocalFree`; plaintext nativo/buffer azzerati.
  La riscrittura Rust **deve** riprodurre esattamente questo schema per poter leggere i file
  esistenti (SID via token di processo, `CryptProtectData` con la stessa entropia).
- **Scrittura**: `Save` normalizza; se nessun segreto → `ShredAndDelete`; altrimenti plaintext
  JSON (camelCase) → DPAPI → header `HWN1` → scrittura atomica **senza backup**; plaintext
  azzerato; errori propagati. `Clear()`: `ShredAndDelete` (sovrascrittura con byte casuali a
  blocchi ≤8192, flush, delete) + eliminazione di `secrets.dat.tmp`; il file `.tmp` residuo
  non deve contenere segreti in chiaro (il payload cifrato può essere sovrascritto/cancellato).
- **UI**: `PasswordBox` sempre vuote (MaxLength 8192, mai precompilate); indicatore
  `Salvata`/`Non salvata`/`Non leggibile`; placeholder "Lascia vuoto per mantenere la chiave
  salvata"; campo vuoto = mantieni; "Salva chiavi" senza campi compilati non scrive nulla;
  "Cancella chiavi salvate" richiede conferma; la verifica DeepSeek salva solo su esito
  positivo; l'API key ufficiale e il token di utilizzo non possono coincidere (rifiuto prima
  di salvare o verificare).
- **Disinstallazione**: l'uninstaller sovrascrive e cancella `secrets.dat`, elimina
  `secrets.dat.tmp` e la cartella `updates`; lascia le impostazioni widget. Nessuna copia dei
  segreti nell'installer, in `widgets\`, `reports\`, `%TEMP%` o log.

---

## 7. CLI, avvio e shell

### 7.1 Flag della CLI (`HWWidgetNext.exe`)

Riconoscimento **case-insensitive** per `--version`, `--help`, `--selftest`, `--import-legacy`,
`--force`, `--hub`; `--data-dir` case-insensitive; `--legacy-dir` (as-built case-sensitive,
consigliato case-insensitive). Precedenza: `--version` → `--help` → `--selftest` →
`--import-legacy` → avvio normale. Se è presente un flag di console e l'output non è
ridiretto, si allega la console del processo padre (`AttachConsole(-1)`).

| Comando | Comportamento | Exit code |
|---|---|---|
| `--version` | Stampa `HW Widget Next <major>.<minor>.<build> (fork sicuro; .NET 10 LTS)` (2.0.0). Non tocca dati. | 0 |
| `--help` | Stampa il testo d'uso (sotto). Non tocca dati. | 0 |
| `--selftest` | Diagnostica offline in directory temporanea casuale `%TEMP%\HWWidgetNext-selftest-<10 hex>`, rimossa al termine; nessuna rete, registro o chiave reale. Stampe `[OK] <nome>` / `[FAIL] <nome>`, finale `Selftest offline: N superati, M falliti`. | 0 se M=0, altrimenti 1 |
| `--import-legacy [--legacy-dir <dir>] [--force] [--data-dir <dir>]` | Importa solo i widget dalla vecchia installazione. Directory legacy default `%APPDATA%\HWWidget`. Se `DataDir` contiene già widget e manca `--force`: nessuna scrittura, messaggio con conteggio; altrimenti converte e salva ogni `settings*.json` valido (anche con `--force`). Per ogni file: messaggi `Importato <id> (<DisplayName>)` / `Saltato <id>: <motivo>` / `Ignorato file non riconosciuto: <nome>`. Chiude con `Importazione completata: N widget, M saltati. Dati in <DataDir>` e con l'avviso `Chiavi, token e profilo WebView NON sono stati copiati: reinseriscili in Hub → Impostazioni app.` | 0 se importati>0 oppure saltati==0; 1 se importati==0 e saltati>0; 2 su eccezione (`Importazione non riuscita: <msg>` su stderr) |
| `--data-dir <dir>` | Override della cartella dati (e quindi della chiave di istanza). Se manca il valore o è vuoto: errore `--data-dir richiede un percorso`, exit 2. Se `--data-dir` compare più volte vince l'ultima. | — |
| `--hub` | Avvia normalmente e apre l'Hub; se l'istanza esiste già, la seconda istanza chiede comunque l'Hub all'istanza attiva. | 0 |
| (nessun flag) | Avvio normale. | 0; 2 su errore risoluzione percorsi; 1 su errore di avvio controller |

**Testo `--help`** (as-built):

```text
HW Widget Next — widget di monitoraggio per Windows 11

Uso:
  HWWidgetNext.exe [--hub] [--data-dir <cartella>]
  HWWidgetNext.exe --import-legacy [--legacy-dir <cartella>] [--force] [--data-dir <cartella>]
  HWWidgetNext.exe --version
  HWWidgetNext.exe --selftest      diagnostica offline, senza rete/registro/chiavi

Note:
  - dati e segreti: %LOCALAPPDATA%\HWWidgetNext (nessuna condivisione con HWWidget)
  - --import-legacy copia SOLO i widget da %APPDATA%\HWWidget; chiavi/token/WebView non vengono toccati
  - istanza singola per cartella dati; --hub apre l'Hub nell'istanza attiva
  - aggiornamenti automatici solo se la build include feed e chiave pubblica fidata
```

Nota: nel raw string C# attuale i backslash sono scritti `\\` e vengono stampati come due
caratteri (`%LOCALAPPDATA%\\HWWidgetNext`); la riscrittura deve stampare i percorsi con un solo
backslash (vedi §10).

**`--import-legacy`** — conversione (`LegacyDto` → `WidgetConfig`): campi legacy
`id/name/hasPos/monitor/offX/offY/width/height/showNet/showCpu/showGpu/showRam/showDisk/showAi/
showDs/aiProviders/aiBudgets/showSecondary/showTitle/order/layout/graphStyleName/theme/backdrop/
panelOpacity/textScale/rowScale/uiScale/colors/graphWidthScale/graphHeightScale/graphSeconds/
intervalSeconds/topmost/keepOnDesktop/locked/clickThrough/closed/softwareRender`. Mapping
stringhe (lowercase): layout `cards|tiles|panel|panelgraph` → enum, altro `Rows`; graph style
`line|bars|step` → enum, altro `Area`; theme `dark|light` → enum, altro `System`; backdrop
`mica|micaalt|acrylic|none` → enum, altro `Blur`. `id` dal nome file (`settings.json`→`main`,
`settings-<id>.json`→`<id>`); file con ID non valido saltato; `settings*.json` **solo nella
cartella radice legacy** (non ricorsivo); `.bak` esclusi; `AiProviders`/`AiBudgets`/`Order`/
`Colors` default se assenti; poi `Sanitized()`. Non legge `keys.dat`, `.bak`, `webview`, né
altri file. `LegacyDir` mancante → messaggio `Cartella legacy non trovata: <dir>`, 0 importati,
exit 0 (saltati==0).

### 7.2 Istanza singola

- Chiave: `InstanceKey` = primi **16 caratteri hex maiuscoli** di
  `SHA-256(UTF8(<SID utente> + "|" + Path.GetFullPath(DataDir).ToUpperInvariant()))`.
- Nomi: mutex `Local\HWWidgetNext.<key>.Instance`; evento auto-reset
  `Local\HWWidgetNext.<key>.ShowHub`.
- Creazione: prima l'evento `ShowHub`, poi il mutex (`initiallyOwned=true`). Se il mutex esiste
  già: `showHubEvent.Set()`, uscita 0. L'istanza attiva ha un thread in ascolto che, a ogni
  segnale, invoca `ShowHub()` sul dispatcher UI. Nessun dato o comando sensibile transita
  dall'evento: solo "mostra Hub".
- `--hub` sull'istanza attiva: apre l'Hub (se già aperto lo attiva).
- Data dir diverse → istanze indipendenti. Test: due istanze stessa data dir → una sola attiva.

### 7.3 Sequenza di avvio e uscita

1. `Program.Main`: flag console; risoluzione `AppPaths` (crea `DataDir` e `widgets\`);
   creazione evento/mutex; istanza singola.
2. `Application` (`OnExplicitShutdown`); handler `DispatcherUnhandledException` e
   `AppDomain.UnhandledException` → `LogError` (append in `reports\error.log`, max 256 KB; mai
   segreti); l'eccezione UI viene marcata gestita.
3. `AppController.Start()`:
   - `Loc.Initialize(paths)` (legge `language.txt`); `ApplyRenderMode()` (dal primo widget se
     esiste, altrimenti da `main`; default `SoftwareRender=true`);
   - `SensorService.Start()`; iscrizione `SnapshotUpdated` → dispatch UI (`Render` priority);
   - `OpenIds()`: se vuoto, crea/riapre `main` (`Closed=false`) e lo salva;
   - per ogni ID apre una `WidgetWindow` (posizione ripristinata, vista costruita, handler
     eventi, `Show()`, `SyncSampling`, eventuale refresh AI iniziale);
   - crea `TrayIcon`; registra hotkey; avvia timer AI 30 s;
   - `SyncSampling()`; `MaybeRefreshAi(forceInitial=true)`; `CheckUpdatesOnStartup()`.
4. Se `--hub` (prima istanza) → `ShowHub()`.
5. Loop messaggi.
6. `ExitAll()`: `_exiting=true`; ferma timer AI; chiude Hub; per ogni finestra salva posizione,
   scollega `CloseRequested`, chiude; `Dispose` (sensor, AI, update, hotkey, tray);
   `Application.Shutdown()`. `Closed` delle finestre aggiorna lista/dettagli/notifiche.

**`--selftest`** verifica almeno: allowlist ID e path traversal; contenimento percorsi;
normalizzazione config (dimensioni finite/clamp, scala/opzioni, colori, ordine, provider,
budget); round-trip `SettingsStore` e `UsedIds`; ogni preset mostra esattamente i propri
elementi; DPAPI round-trip reale su directory temporanea, nessun segreto in chiaro, nessun
`.bak`, `Clear` effettivo; catalogo ≥14 lingue e traduzioni IT/EN; palette dark/light; formati
`Rate` e `CurrencyMoney` (CNY/USD).

### 7.4 Tray

- `NotifyIcon` con icona applicazione (fallback disegnato 32×32: cerchio scuro, tre barre
  azzurra/ambra/turchese); tooltip `HW Widget Next` oppure `HW Widget Next — HUD attivo
  (Ctrl+Alt+H)` se almeno un widget è in HUD.
- **Clic sinistro**: dopo 280 ms (per distinguerlo dal doppio clic) → `ToggleAllVisible()`:
  se almeno una finestra è visibile nasconde tutte; altrimenti mostra tutte; aggiorna
  campionamento. **Doppio clic**: annulla il timer, apre/attiva l'Hub. **Tasto destro**:
  menu contestuale (tema del primo widget o `main`):
  - `Mostra / nascondi widget`;
  - `Clic attraverso (HUD)` (checkable, stato = `AnyHud`, azione `SetHudAll`);
  - `Hub di controllo…`;
  - `Nuovo widget` → sottomenu con gli 8 preset (etichette);
  - `Avvia con Windows` (checkable, stato `StartupEnabled`);
  - separatore; `Esci da HW Widget`.
- **HUD attivato** (per tutti o per widget): palloncino titolo `Modalità HUD attiva`, testo:
  se hotkey ok `"Il widget non riceve più i clic. Premi Ctrl+Alt+H oppure usa il menu dell'icona
  nel tray per disattivarla."`, altrimenti `"Il widget non riceve più i clic. Usa il menu
  dell'icona HW Widget Next nel tray per disattivarla."`; durata 6000 ms. Tooltip aggiornato.
- Uscita: nasconde e libera l'icona.

### 7.5 Hotkey, autostart, HUD, Win+D

- **Hotkey**: finestra messaggi nascosta; `RegisterHotKey(id=1, MOD_CONTROL|MOD_ALT, 'H')`;
  se fallisce `MOD_CONTROL|MOD_SHIFT`. `HotkeyText` = `Ctrl+Alt+H` o `Ctrl+Shift+H` o
  "non disponibile"; `HotkeyOk` booleano. `WM_HOTKEY (0x0312)` → `ToggleHudAll()`. In uscita
  `UnregisterHotKey` e chiusura sink. Se la registrazione fallisce l'app funziona comunque
  (HUD dal menu/tray). L'Hub mostra la scorciatoia effettiva o "non disponibile".
- **Autostart**: chiave `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, valore
  `HWWidgetNext` = `"<percorso completo exe>"` (con virgolette). `IsEnabled` = valore stringa
  non vuoto. `Set(true, exe)` scrive il percorso dell'eseguibile corrente; `Set(false)` elimina
  il valore (anche se assente). Errori mostrati con MessageBox "Impossibile modificare l'avvio
  automatico: <msg>". Nessuna scrittura all'avvio; nessuna correzione automatica.
- **HUD**: stato per-widget `clickThrough`; `AnyHud` = almeno un widget in HUD; hotkey e voce
  tray togglano tutti; menu/Hub togglano il singolo; persistito in configurazione; effetto
  `WS_EX_TRANSPARENT` + `WM_NCHITTEST=-1` (nessun clic, nessun menu); tray sempre raggiungibile.
- **Win+D (`KeepOnDesktop`)**: descritto in §4.9; owner desktop + blocco minimizzazione +
  watchdog 3 s; persiste in configurazione; attivabile da menu e Hub.

### 7.6 Menu contestuale del widget

Tema della palette corrente; voci (tutte le etichette sono nel catalogo):

- **Contenuto**: `Rete (upload/download)`, `CPU`, `GPU`, `RAM`, `Disco (lettura/scrittura)`
  (toggle, rebuild), separatore, `Preset: Tutto`, `Preset: solo CPU`, `Preset: solo GPU`,
  `Preset: solo RAM`, `Preset: solo rete`, `Preset: CPU + GPU`, `Preset: solo AI`, `Preset:
  solo DeepSeek`. *(Solo i 5 toggle; AI/DeepSeek si gestiscono dall'Hub. Il comportamento del
  preset è quello di `ApplyMenuPreset`; vedi §10 per "Tutto".)*
- **Layout**: `Righe compatte`, `Card per elemento`, `Tessere (icona + barra)`, `Pannello a
  sezioni (barre)`, `Pannello con grafici`.
- **Grafici**: `Stile` (Area/Linea/Barre/Scalini); `Larghezza` (`Più stretti −` = −0,2, `Più
  larghi +` = +0,2 clamp 0,3..4, `Normale` = 1); `Altezza` (−0,15/+0,15 clamp 0,4..3, Normale);
  `Durata` (30 secondi, 1 minuto, 3 minuti, 5 minuti, 10 minuti).
- **Aspetto**: `Tema` (Come Windows/Chiaro/Scuro); `Sfondo` (Acrylic sfocato (sempre), Mica,
  Mica Alt, Acrylic (finestra attiva), Nessuno (pannello pieno)); `Opacità pannello`
  (Trasparente 0%, 25%, 45%, 70%, 100%); `Testo` (−0,1/+0,1 clamp 0,6..2,2, Normale);
  `Righe` (−0,15/+0,15 clamp 0,6..3, Normale); `Scala interfaccia (tutto)` (−10%/+10% clamp
  0,5..2,5, 75%, 100%, 125%, 150%); `Dimensione widget` (Piccolo 240, Medio 360, Grande 480,
  Adatta altezza).
- **Colori dei misuratori**: sottomenu per CPU, GPU, RAM, Disco, Rete, DeepSeek con
  `Automatico (per soglia)` + 8 swatch.
- **Posizione**: `Sposta sul monitor` (voci `Monitor N · L×A` + `(principale)`), `Sempre in
  primo piano`, `Tieni sul desktop (Win+D)`, `Blocca posizione e dimensioni`, `HUD: clic
  attraverso (Ctrl+Alt+H)`, `Reimposta posizione`.
- **Aggiornamento**: `0,5 secondi`, `1 secondo`, `2 secondi`.
- **Sistema**: `Avvia con Windows`, `Nuovo widget` (8 preset), `Hub di controllo…`, `Rendering
  CPU (se compare l'overlay NVIDIA)`, separatore, `Chiudi questo widget`, `Esci da HW Widget`.

Comportamento: ogni modifica muta la config, la normalizza, applica live (`ApplyConfig`) e
salva. `Chiudi questo widget` imposta `Closed=true`, salva posizione e chiude (l'Hub lo elenca
tra i widget chiusi). `Esci` termina l'app. `Reimposta posizione` azzera `HasPosition` e
riposiziona. `Sposta sul monitor` sposta e salva. Il menu non compare in HUD.

### 7.7 Hub di controllo

- **Finestra**: 980×720 (ridotta a `workArea−40` se lo schermo è più piccolo; fallback 980×720
  se work area <400×300); min 760×480 (o cap); `WindowStyle=None`, `ResizeMode=NoResize`,
  `ShowInTaskbar=true`, sfondo quasi trasparente + blur DWM; massimizzabile con doppio clic
  sulla title bar (dentro l'area di lavoro, taskbar visibile); raggio 12 (0 da massimizzata);
  title bar 44 px con icona `\uE945`, titolo `Hub di controllo`, pulsanti Riduci a icona e
  Chiudi; trascinamento dalla title bar; `Esc` chiude l'Hub salvo che il focus sia su un
  campo di testo o un ComboBox aperto; al caricamento il focus va alla voce di navigazione
  attiva; scroll per pagina ricordato; palette scura; font Segoe UI Variable Text.
- **Layout**: sidebar 226 px (sfondo leggermente chiaro, bordo destro) con:
  - `Aggiungi widget` (sottotitolo `Nuovi pannelli`, icona `\uE710`);
  - intestazione `WIDGET`; una voce per ogni widget vivo, titolo = `DisplayName` tradotto,
    sottotitolo = etichetta layout, icona `\uE9D9`;
  - intestazione `APPLICAZIONE`; `Impostazioni app` (sottotitolo `Avvio, tray, uscita`, icona
    `\uE713`).
  Contenuto scrollabile a destra (padding 26,18,26,26).
- **Navigazione e aggiornamento**: chiavi pagina `add`, `widget:<id>`, `app`. Nessun polling:
  l'Hub si iscrive a `WidgetsChanged` e `AiUpdated`. Le modifiche fatte dall'Hub stesso non
  ricostruiscono la pagina (aggiornamento live di etichette/switch/ordine); si ricostruisce per
  navigazione, aggiunta/chiusura widget, cambio lingua, modifiche esterne o chiusura del widget
  corrente (si passa al vicino o a `Impostazioni app`). Focus e scroll vengono ripristinati.
- **Pagina "Aggiungi widget"**: intestazione `Aggiungi widget` + descrizione "Crea un nuovo
  pannello: puoi averne quanti vuoi, ognuno con posizione, dimensioni e contenuto propri.";
  sottotitolo `Scegli il widget da creare`; 8 card preset (icona, etichetta, descrizione,
  pulsante `Crea`; tooltip = descrizione; `id` accessibilità `create-<chiave|all>`,
  `preset-<chiave|all>`); dopo la creazione naviga alla pagina del nuovo widget.
- **Pagina widget** (header `Widget “<nome>”`, sottotitolo "Modifiche applicate subito: quello
  che cambi qui si vede immediatamente sul widget."):
  - **Azioni**: `Porta davanti` ( mostra e attiva; `BringToFront` riapplica Topmost); `Adatta`
    (altezza al contenuto); `Chiudi` (chiude il widget, resta salvato).
  - **Composizione**: Nome (max 64; commit su Invio/perdita focus; vuoto = nome dedotto);
    Layout; Tema; Materiale; expander `Elementi visibili` con switch: Rete, CPU, GPU, RAM,
    Disco, DeepSeek (saldo, uso e spesa del mese), Metriche secondarie, Titolo "HW Widget" nel
    pannello; expander `Sezione AI`: switch `Mostra la sezione AI`, switch provider `DeepSeek
    (saldo API)`, `ChatGPT (spesa API + token dei log)`, `Claude (spesa API + token dei log)`,
    tre campi budget mensile USD (`Budget mensile DeepSeek/ChatGPT/Claude (USD)`, 0 = non
    impostato; validazione: numero finito 0..1.000.000, virgola o punto, arrotondato a 2
    decimali, errore inline "Importo non valido: usa un numero tra 0 e 1.000.000 (0 = non
    impostato)."); expander `Ordine degli elementi` con righe per elemento e pulsanti su/giù
    (primo/ultimo disabilitati; il primo = in alto).
  - **Dimensioni** (slider): `Scala generale` 0,5..2,5 step 0,05; `Dimensione testo` 0,6..2,2
    step 0,05; `Altezza elementi` 0,6..3 step 0,05; `Larghezza finestra` 180..1200 step 10
    (px); `Altezza finestra` 120..1400 step 10 (px); `Opacità pannello` 0..1 step 0,05.
  - **Grafici**: `Stile` (4), `Durata` (30/60/180/300/600 s), `Aggiornamento` (0,5/1/2 s);
    `Larghezza grafici` 0,3..4 step 0,1; `Altezza grafici` 0,4..3 step 0,1.
  - **Colori dei misuratori**: card per CPU, GPU, RAM, Disco, Rete, DeepSeek: pulsante
    `Automatico`, 8 swatch, campo hex (accetta `#RRGGBB`, `RRGGBB` senza cancelletto, `auto`
    oppure vuoto = `auto`; normalizza a maiuscolo; errore inline "Valore non valido: usa
    #RRGGBB oppure auto.").
  - **Comportamento**: switch `Sempre in primo piano`, `Tieni sul desktop` (testo: resta
    visibile con Win+D; se Explorer si riavvia riapri il widget), `Blocca posizione`, `HUD:
    clic attraverso`, `Rendering CPU`; card `Monitor` con un pulsante per schermo
    (`DeviceName` + `★` se primario; sposta il widget e lo salva).
- **Pagina "Impostazioni app"** (header `Impostazioni app`, sottotitolo "Comportamento
  generale di HW Widget su questo PC."):
  - **Lingua**: ComboBox con le 14 lingue; cambio immediato (persistito in `language.txt`,
    applicato a Hub e widget, ricostruzione pagina).
  - **AI e chiavi API**: card informative (spiegazione fonti; istruzioni token DeepSeek con
    espressione `JSON.parse(localStorage.userToken).value` e pulsante `Apri
    platform.deepseek.com nel browser` — URL fisso `https://platform.deepseek.com/`; avviso
    credenziale di sessione); card `Chiavi`: percorso `secrets.dat`, avviso DPAPI/same-user e
    "Nessun backup", 4 campi PasswordBox con indicatore (`Salvata`/`Non salvata`/`Non
    leggibile`), hint e placeholder; riga `Intervallo di aggiornamento automatico` (ComboBox
    5 minuti / 15 minuti / 1 ora / 3 ore) con sottotitolo "Con widget AI o DeepSeek aperti, i
    dati vengono riletti con questo intervallo."; pulsanti `Salva chiavi`, `Rileggi ora`,
    `Verifica e salva token DeepSeek`, `Cancella chiavi salvate`; etichette di stato
    (`keys-status`, `verify-status`, `ai-status` con "Lettura AI in corso…", "Ultima lettura AI
    completata alle HH:mm:ss.", "Lettura AI non ancora eseguita in questa sessione.").
  - **Aggiornamenti**: versione installata; se canale non configurato: avviso "
    Aggiornamenti automatici disattivati in questa build (canale non configurato)" e nessuna
    richiesta di rete; se configurato: switch `Controlla all'avvio`; pulsante `Controlla
    aggiornamenti`; feedback; descrizione del canale firmato.
  - **Avvio e accesso**: switch `Avvia con Windows`; card `Hub dal tray` valore `Attivo`; card
    `Scorciatoia HUD` valore = hotkey effettiva o `non disponibile` (mono).
  - **Manutenzione**: `Chiudi tutti` (chiude tutti i widget salvandoli); `Esci` (termina
    l'app); sezione `Widget chiusi` (solo se presenti) con card e pulsante `Riapri` per
    ciascun widget chiuso.
  - **Informazioni**: `Cartella dati` (percorso selezionabile), `Versione`, card `Separazione
    dalla vecchia HWWidget` (testo: dati separati, `%APPDATA%\HWWidget` vs
    `%LOCALAPPDATA%\HWWidgetNext`).
- **Errori Hub**: le azioni che falliscono mostrano un'etichetta di errore locale (mai segreti);
  `LastError` per diagnostica.
- **Limite widget**: 64; creazione oltre il limite → MessageBox informativo e nessuna
  navigazione.

### 7.8 Aggiornamenti firmati e finestra di aggiornamento

- **Configurazione di build**: metadata assembly `UpdateFeedUrl` e `UpdatePublicKeyPem`. Se
  mancano, non sono validi o sono duplicati in conflitto → canale **spento** (`IsConfigured =
  false`), `ConfigError` esplicativo, **nessuna richiesta di rete** (nemmeno all'avvio o dal
  pulsante). Con canale spento l'Hub mostra l'avviso e `Controlla aggiornamenti` mostra un
  MessageBox informativo; `UpdateService` non effettua chiamate.
- **Feed**: URL HTTPS validato (no userinfo/porta/frammento/IP letterali/localhost/punto
  finale; solo DNS; max 4096; niente spazi/controlli); timeout 20 s; risposta 200; manifest
  letto max 64 KB; redirect gestiti **manualmente** max 3 (301/302/303/307/308), ogni hop
  rivalidato contro l'allowlist; altri 3xx → errore. Allowlist: host del feed; se il feed è
  GitHub (`github.com`, `api.github.com`, `*.github.com`) anche `github.com`,
  `objects.githubusercontent.com`, `release-assets.githubusercontent.com`.
- **Manifest schema 1** (JSON rigoroso: niente commenti/trailing comma, profondità max 4,
  campi sconosciuti o duplicati rifiutati; campi ammessi: `schema`, `version`, `tag`,
  `assetName`, `assetUrl`, `sha256`, `size`, `publishedAt`, `notes`, `signature`):
  - `schema` intero = 1; `version` canonica `x.y.z` o `x.y.z.w` (niente zeri iniziali/spazi);
    `tag` = `version` oppure `v`+`version`; `assetName` **esattamente**
    `HWWidgetNextSetup.exe`; `assetUrl` HTTPS valido (stessa validazione sintattica) e host
    nell'allowlist; `sha256` 64 cifre hex (normalizzate lowercase); `size` intero in
    `[5 MiB, 400 MiB]`; `publishedAt` ISO-8601 UTC (suffisso `Z`/`+00:00`/`+0000`, offset 0;
    canonico `yyyy-MM-ddTHH:mm:ssZ`); `notes` stringa o null, max 16.000 caratteri;
    `signature` base64 canonico di **64 byte** (ECDSA P-256/SHA-256, IEEE P1363).
  - **Anti-downgrade**: versione manifest strettamente maggiore della versione corrente
    (componenti mancanti = 0; `2.0.1.0` ≡ `2.0.1`). Versione corrente = `2.0.0` (assembly Core).
  - **Forma canonica firmata** (UTF-8, LF, ordine fisso, LF finale; `signature` esclusa):

    ```text
    HWWidgetNext.UpdateManifest.v1
    schema=1
    version=<x.y.z | x.y.z.w>
    tag=<version | v+version>
    assetName=HWWidgetNextSetup.exe
    assetUrl=<URI https assoluto normalizzato>
    sha256=<64 hex minuscoli>
    size=<intero decimale>
    publishedAt=<yyyy-MM-ddTHH:mm:ssZ>
    notes=<base64 UTF-8 di notes, vuoto se assente>
    ```

  - Verifica firma con chiave pubblica P-256 incorporata (PEM singolo blocco SPKI `PUBLIC
    KEY`, nessun testo extra; `VerifyData` SHA-256/IEEE P1363). Qualsiasi anomalia → manifest
    rifiutato con `Ok=false`, `Update=null`, messaggio senza segreti. Se il manifest valido non
    è più recente → messaggio `Nessun aggiornamento: la versione X non è strettamente maggiore
    della versione corrente Y.`
- **Download installer**: solo se l'info proviene dal feed configurato; asset URL validato e
  in allowlist; nome esatto; size in range; sha256 valido. GET con redirect manuali (max 3,
  rivalidati); risposta 200; `Content-Length` se presente deve essere uguale alla size
  firmata; directory `updates\run-<guid>` (contenimento verificato, no collisioni); file
  `HWWidgetNextSetup.exe` creato con `CreateNew`, `FileShare.None`, `WriteThrough`; limite
  esatto alla size firmata; SHA-256 incrementale; flush su disco; confronto in tempo costante
  dell'hash; progressi limitati (~10/s, monotoni, 0→1); su qualsiasi errore/annullamento
  cleanup completo di file e directory; timeout download 15 min.
- **Avvio installer**: `UseShellExecute=false`, `WorkingDirectory` = directory del file,
  argomenti `--update`, `--wait-pid`, `<pid corrente>`; il file deve esistere, chiamarsi
  `HWWidgetNextSetup.exe` e stare sotto `updates\`; nessun `--update-silent`; nessuna
  installazione senza conferma; nessun download automatico senza conferma.
- **Avvio automatico del controllo**: solo se canale configurato e
  `preferences.checkUpdatesOnStartup=true`; thread in background, attesa 8 s, `CheckAsync`;
  se aggiornamento disponibile → `PromptAndInstall` sul thread UI; errori ignorati.
- **Prompt**: MessageBox `Nuova versione <tag> disponibile.` + dimensione installer in MB
  (`size/1048576:0.0`), data locale `yyyy-MM-dd HH:mm`, `Firma e integrità: verificate prima
  dell'esecuzione.`, eventuali note (max 900 caratteri + `…`), domanda `Scaricare e installare
  adesso? HW Widget Next verrà chiuso e riaperto.`; Sì → `UpdateWindow`, No → nulla.
- **UpdateWindow**: titolo `Aggiornamento HW Widget Next <tag>`, 480×270, senza cornice, blur;
  barra di progresso; stato `Preparazione del download…` → `Download in corso…` → `Download
  verificato (SHA-256). Avvio dell'installer…`; annulla durante il download; dopo successo
  attende 350 ms, `LaunchInstaller`, `ExitAll`; annullato → `Download annullato. Nessun file è
  stato eseguito.` + pulsante `Chiudi`; errore → `Aggiornamento non riuscito: <msg>` +
  `Riprova`; chiusura finestra annulla il download.
- **Manuale**: `Controlla aggiornamenti` nell'Hub: se non configurato → MessageBox
  informativo; se configurato → `CheckAsync`; nessun aggiornamento → MessageBox con messaggio;
  disponibile → prompt. Errori → MessageBox `Controllo aggiornamenti non riuscito: <msg>`.
- `UpdateWindow` non è un canale separato: l'unica fiducia è la chiave pubblica P-256
  incorporata; il canale resta spento nelle build senza feed+chiave.

### 7.9 Installer (`HWWidgetNextSetup.exe`)

- **Manifest**: `asInvoker`, DPI `PerMonitorV2`, Windows 10/11 x64. GUI WPF per-utente.
- **Payload**: risorse incorporate `HWWidgetNext.exe` e `HWWidgetNext.sha256`; `VerifyPayload`
  ricalcola SHA-256 e rifiuta se non corrisponde (errore `Integrità del payload non verificata:
  installazione annullata.`); `--verify` stampa `Payload HW Widget Next <ver> · <size> byte ·
  SHA-256 <sha> · OK` ed esce 0 (1 su errore), senza installare nulla.
- **Installazione** (`Install(startup, desktop)`): verifica payload; `TargetDir =
  %LOCALAPPDATA%\Programs\HWWidgetNext`; scrittura atomica: temp `.<10hex>.new` esclusivo,
  durare su disco, `File.Replace` con backup `HWWidgetNext.exe.previous` (o `Move`), rollback
  su errore; copia dell'installer in `TargetDir\HWWidgetNextSetup.exe` (atomica, temporaneo
  `.setup`); crea `%APPDATA%\Microsoft\Windows\Start Menu\Programs\HW Widget Next.lnk` e,
  se scelto, `Desktop\HW Widget Next.lnk` con `IShellLinkW`/`IPersistFile` (descrizione "HW
  Widget Next — monitor di sistema in stile acrylic"); scrive `HKCU\...\Run\HWWidgetNext` =
  `"<TargetExe>"` solo se `startup`, altrimenti rimuove; crea voce
  `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\HWWidgetNext` con `DisplayName`,
  `DisplayVersion`, `Publisher`, `DisplayIcon`, `InstallLocation`, `UninstallString` =
  `"<SetupCopy>" --uninstall`, `NoModify=1`, `NoRepair=1`, `EstimatedSize` (KB).
- **Aggiornamento** (`--update [--wait-pid <pid>]`): richiede installazione esistente; attende
  il PID indicato solo se il suo percorso è l'eseguibile installato (max 12 s), poi attende gli
  altri processi con lo stesso percorso (max 4 s); se qualcuno resta attivo → errore `Chiudi HW
  Widget Next prima di aggiornare.`; conserva stato autostart e collegamento desktop; reinstalla
  (hash verificato); riavvia `TargetExe` (`UseShellExecute=true`).
- **Disinstallazione** (`--uninstall`, conferma obbligatoria): chiude solo i processi il cui
  percorso è l'eseguibile installato; rimuove il valore Run se contiene `HWWidgetNext`, la
  chiave Uninstall, i due collegamenti; sovrascrive/cancella `secrets.dat`, elimina
  `secrets.dat.tmp` e `updates\`; elimina i file sotto `TargetDir`, con l'installer in
  esecuzione rimosso al riavvio (`MoveFileEx` delay-until-reboot) e rimozione differita della
  cartella; **lascia** `%LOCALAPPDATA%\HWWidgetNext` (impostazioni widget) e lo dichiara; se
  restano file lo segnala. `--uninstall` senza installazione: messaggio e uscita.
- Nessun privilegio admin, nessun servizio, nessuna terminazione di processi omonimi di altri
  percorsi, nessuna modalità silenziosa.

---

## 8. Vincoli di sicurezza da mantenere nella riscrittura

Queste regole sono **MUST** e non negoziabili; derivano da `docs/SICUREZZA.md` e sono
verificate dai test. La riscrittura Rust/Tauri deve preservarle o migliorarle, mai allentarle.

### 8.1 Rete

1. **HTTPS fisso**: solo endpoint HTTPS assoluti con host esatto in allowlist
   (`api.deepseek.com`, `platform.deepseek.com`, `api.openai.com`, `api.anthropic.com`; per
   gli aggiornamenti l'host del feed e, se GitHub, i tre host release). Nessun URL costruito da
   input utente; nessun proxy/endpoint configurabile dall'utente; nessun header di auth verso
   host diversi.
2. **Niente redirect** per le chiamate AI: un 3xx è errore, nessun secondo invio. Per gli
   aggiornamenti solo redirect manuali (max 3) verso host in allowlist; nessun redirect
   automatico, nessun cross-host, nessun IP letterale/localhost/porta esplicita/userinfo/
   frammento.
3. **Limiti**: risposte AI ≤ **4 MB** (streaming, controllo `Content-Length` + byte letti);
   manifest ≤ 64 KB; asset installer in `[5 MiB, 400 MiB]` con dimensione esatta; timeout AI
   20 s totale, connect 8 s; timeout controllo aggiornamenti 20 s, download 15 min. Nessuna
   decompressione automatica (o, se abilitata, limite sul corpo decompresso).
4. **TLS di sistema**, nessun bypass di certificati, nessun pinning, nessun callback
   permissivo; `UseCookies=false`; nessun header di default contenente credenziali.
5. **Nessuna telemetria**, nessun analytics, nessun crash report remoto, nessun caricamento di
   risorse remote (font, icone, script, immagini). Le uniche connessioni sono quelle avviate
   da azioni dell'utente o dai timer documentati: refresh AI (manuale o con widget AI/DeepSeek
   aperto), controllo aggiornamenti (solo se canale configurato e preferenza attiva), apertura
   esplicita del browser su URL fisso.
6. **Errori e log senza segreti**: mai token, chiavi, header, corpi di risposta, query
   contenenti segreti in messaggi, eccezioni, `Status`, `error.log` o UI; nessun dump di
   risposte in `%TEMP%` o altrove; `error.log` ≤ 256 KB.

### 8.2 Segreti

7. **DPAPI CurrentUser + entropia** con lo schema esatto di §6.9 (`HWN1` + blob;
   `CRYPTPROTECT_UI_FORBIDDEN`; entropia `SHA256("HWWidgetNext.Secrets.v1|" + SID + "|
   HW Widget Next")`), file unico `secrets.dat`, **nessun backup**, nessuna copia in chiaro,
   azzeramento dei buffer, errori di scrittura propagati, cancellazione con sovrascrittura
   (clear + disinstaller). La riscrittura deve poter leggere i file esistenti (compatibilità
   SID/entropia) o dichiarare esplicitamente la perdita delle credenziali con consenso
   dell'utente; la compatibilità è il requisito raccomandato.
8. **UI segreti**: campi password mai precompilati; un campo vuoto = mantieni; lo stato mostra
   solo presenza; "Cancella chiavi" chiede conferma; la verifica DeepSeek salva solo su esito
   positivo; token == API key rifiutato prima di ogni invio; normalizzazione e limiti (8192,
   no control/CRLF); nessun segreto nei messaggi di errore.
9. **Limite dichiarato**: DPAPI e ACL non isolano da malware same-user. Non promettere il
   contrario; documentarlo in UI e docs.

### 8.3 WebView (Tauri) e contenuti locali

10. **WebView solo locale**: nella riscrittura Tauri il frontend deve essere caricato
    esclusivamente da asset inclusi nel bundle (protocollo custom/asset locali, `tauri://` o
    equivalente). Nessuna navigazione verso origini remote, nessun iframe/script/font/immagine
    remoti, nessun server di sviluppo in produzione, nessun listener di rete in ascolto
    (`0.0.0.0`/LAN proibiti; se serve un IPC, solo canali Tauri locali o loopback
    strettamente necessario e documentato).
11. **CSP rigorosa** (`default-src 'self'`; niente `unsafe-eval`; niente origini remote; solo
    gli asset locali) e **allowlist dei comandi Tauri**: esporre solo i comandi necessari
    (config, sensori, AI, segreti, finestre, tray/HUD, update, import), con validazione lato
    Rust degli input; nessun accesso generico a filesystem/shell/processi/HTTP dal WebView;
    nessun `eval` di contenuto remoto. In Tauri: niente plugin `shell`/`fs` aperti al
    frontend; apertura browser solo tramite comando dedicato con URL costante.
12. **Nessuna acquisizione automatica di token/cookie/sessione**: niente WebView2 persistente,
    niente hook JS su `*.deepseek.com`, niente lettura di `localStorage`/`Authorization`, niente
    profilo browser. Il token di utilizzo DeepSeek si incolla solo a mano nell'Hub, viene
    verificato fail-closed e cifrato. L'apertura di `https://platform.deepseek.com/` avviene
    solo nel browser di sistema da pulsante esplicito, con URL costante.
13. **Nessun contenuto remoto eseguito** e nessun aggiornamento del frontend fuori dal canale
    firmato: il codice dell'app è quello del bundle; niente URL di script configurabili.

### 8.4 Aggiornamenti e installer

14. **Canale spento di default**: senza feed HTTPS valido + chiave pubblica P-256 valida
    incorporati in build, nessuna richiesta di rete, nessun download, nessuna installazione;
    l'Hub lo dichiara. Il canale non è attivabile da configurazione utente o file.
15. **Manifest firmato** ECDSA P-256/SHA-256 (IEEE P1363, 64 byte, base64 canonico) sulla
    forma canonica di §7.8; anti-downgrade stretto; `assetName` esatto; hash SHA-256 e
    dimensione obbligatori; data UTC; allowlist host derivata dal feed; JSON rigoroso (niente
    campi sconosciuti/duplicati, niente commenti/trailing comma, profondità max 4); qualunque
    anomalia rifiuta. La chiave privata non sta nel repository né nel bundle.
16. **Download**: file esclusivo in directory casuale per tentativo sotto `updates\`,
    contenimento verificato, `Content-Length` coerente se presente, limite esatto alla
    dimensione firmata, SHA-256 incrementale verificato prima dell'esecuzione, cleanup su
    errore/annullamento, progressi limitati; mai eseguire file da `%TEMP%` o da percorsi non
    verificati.
17. **Nessun aggiornamento silenzioso**: conferma utente esplicita, finestra con progresso e
    annullamento; avvio installer diretto (niente shell) con `--update --wait-pid <pid>`, solo
    per `HWWidgetNextSetup.exe` dentro `updates\`. Il canale ufficiale non deve introdurre
    `--update-silent` né auto-installazioni.
18. **Installer**: `asInvoker`, per-utente, payload SHA-256 verificato prima di scrivere,
    staging + replace atomico + rollback, `IShellLinkW`, Run HKCU solo se selezionato,
    disinstallazione con conferma, terminazione solo di processi con il percorso installato,
    pulizia segreti e download, nessuna elevazione/servizio.
19. **Firma Authenticode**: gli artefatti attuali non hanno certificato commerciale; la fiducia
    degli aggiornamenti è nella chiave P-256. Non introdurre verifiche di firma Authenticode
    come sostituto della firma del manifest; per distribuzione pubblica raccomandarla in
    aggiunta. Documentare i rischi residui (compromissione chiave privata, CA/proxy di
    sistema, same-user malware, API interne DeepSeek non ufficiali).

### 8.5 Dati locali, IPC, runtime

20. **Dati in `%LOCALAPPDATA%\HWWidgetNext`** (non Roaming), separati dalla vecchia HWWidget;
    nessuna scrittura in `%APPDATA%\HWWidget`; nessuna condivisione con la vecchia versione.
21. **ID e percorsi**: allowlist ID `[A-Za-z0-9][A-Za-z0-9_-]{0,31}`; ogni percorso risolto e
    contenuto in `widgets\`/`updates\`; limiti di lettura (config 256 KB, preferenze 32 KB,
    segreti 64 KB, legacy 256 KB, manifest 64 KB); niente path traversal; niente deserializzazione
    polimorfica; limiti di profondità JSON; scritture atomiche; backup solo per le impostazioni
    widget, mai per i segreti.
22. **Import legacy**: legge **solo** `settings*.json` nella radice della cartella legacy;
    non apre `keys.dat`, `.bak`, `webview` né altri file; nessun segreto importato; richiede
    `--force` per sovrascrivere.
23. **Istanza singola**: nomi mutex/evento derivati da SID + data dir (16 hex di SHA-256);
    l'evento può solo chiedere di mostrare l'Hub; nessun dato/comando sensibile; nessun nome
    prevedibile condiviso tra utenti; un same-user può creare il mutex prima dell'app (DoS di
    avvio) o aprire l'Hub: rischio basso accettato e documentato.
24. **Autostart**: solo `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\HWWidgetNext`,
    scritto solo su azione esplicita dell'utente; nessuna correzione automatica; rimozione
    esplicita.
25. **Native e runtime**: NVML solo da percorsi assoluti di sistema (`System32\nvml.dll`,
    `ProgramFiles\NVIDIA Corporation\NVSMI\nvml.dll`), export risolti con verifica; PDH con
    contatori inglesi; `GetIfTable2`/`GetSystemTimes`/`GlobalMemoryStatusEx`/
    `CallNtPowerInformation`/`GetSystemFirmwareTable` read-only; niente WMI/COM; niente
    admin/servizi/porte in ascolto; manifest `asInvoker` + `PerMonitorV2` + `longPathAware`;
    nessuna DLL risolta per nome dalla directory utente.
26. **Diagnostica**: `--selftest` offline (nessuna rete, registro, chiave reale) in directory
    temporanea casuale creata e rimossa; `--version`/`--help` non toccano dati; nessun flag di
    test o dump grezzo in release; nessuna scrittura in `%TEMP%` con nome fisso; errori
    imprevisti solo in `reports\error.log` ≤256 KB senza segreti.
27. **Localizzazione**: testi UI da catalogo (o risorsa equivalente) senza interpolazione di
    input non validati in URL/comandi; nessuna esecuzione di comandi di sistema; unica apertura
    browser = URL fisso HTTPS da pulsante esplicito.
28. **Tauri**: aggiornare solo tramite il canale firmato (non usare l'updater Tauri generico con
    chiavi/semantiche diverse senza equivalente verifica descritta); proteggere i comandi IPC
    con validazione; non esporre il filesystem oltre DataDir/percorsi necessari; non lasciare
    devtools/console di debug in release; niente `withGlobalTauri` non necessario; capability
    minime per finestra (widget, hub, update).

---

## 9. Criteri di accettazione verificabili (riscrittura Rust + Tauri)

I criteri sono **bloccanti** salvo diversa indicazione. Ogni criterio deve essere coperto da
test automatici offline (fixture, handler HTTP finto, directory temporanea) o da una procedura
manuale riproducibile documentata. La suite C# esistente (2.771 check in `tests/`) è il
riferimento di parità: ogni gruppo deve avere un equivalente Rust (vedi §9.2).

### 9.1 Elenco criteri

**Avvio, CLI, istanza**

- **AC-CLI-01** `--version` stampa esattamente il formato previsto e termina 0 senza creare
  file; `--help` stampa il testo d'uso e termina 0; il controllo è case-insensitive; i flag
  hanno la precedenza definita in §7.1.
- **AC-CLI-02** `--data-dir <dir>` isola dati e istanza; `--data-dir` senza valore esce 2 con
  messaggio; con due `--data-dir` vince l'ultimo; due processi con data dir diverse convivono.
- **AC-CLI-03** Istanza singola: seconda istanza con stessa `(SID, dataDir)` → exit 0, nessuna
  seconda finestra, notifica `ShowHub` all'istanza attiva; `--hub` apre/attiva l'Hub; chiave
  = primi 16 hex di `SHA-256(SID + "|" + DataDir assoluta in maiuscolo)` verificata con
  vettore noto.
- **AC-CLI-04** `--selftest` non tocca rete/registro/chiavi reali, crea una directory
  temporanea casuale, non lascia residui, stampa `[OK]/[FAIL]` e il riepilogo, esce 0/1;
  include tutti i controlli elencati in §7.3.
- **AC-CLI-05** `--import-legacy`: importa solo `settings*.json` dalla radice legacy; ignora
  `.bak`, `keys.dat`, `webview` e file non riconosciuti; conversione campi/mapping enum
  conforme; `--force` necessario se `widgets\` non è vuota; messaggi e exit code 0/1/2;
  `--legacy-dir` mancante → messaggio e 0.
- **AC-CLI-06** Primo avvio senza widget: crea/riapre `main`, lo salva, lo posiziona in alto a
  destra (24 px) e ne adatta l'altezza; gli avvii successivi ripristinano widget aperti,
  posizioni, dimensioni e stato chiuso; i widget chiusi si riaprono dall'Hub.
- **AC-CLI-07** Un'eccezione non gestita viene registrata in `reports\error.log` senza segreti;
  il file viene ruotato se >256 KB; l'app resta in esecuzione dopo un'eccezione UI.

**Configurazione e dati**

- **AC-DATA-01** Round-trip `WidgetConfig` schema 2: lettura di JSON esistenti (camelCase, enum
  stringa, commenti/trailing comma, proprietà sconosciute ignorate, campi mancanti → default),
  scrittura stabile con tutti i campi; file scritti dalla riscrittura leggibili dalla build C#
  (rollback) e viceversa.
- **AC-DATA-02** `Sanitized()`: tutti i clamp/default della tabella §2.3 (inclusi
  `NaN/±Infinity`, width/height, offset, opacità, scale, `graphSeconds`, `intervalSeconds`,
  enum non validi, colori, ordine, provider, budget, nome 64 + controlli, `Id` non valido →
  `main`, almeno un elemento visibile → `ShowCpu=true`); idempotenza.
- **AC-DATA-03** Persistenza: scrittura atomica (nessun tmp residuo), `.bak` ruotato solo per i
  widget, fallback a `.bak` se il principale è corrotto/oversize, default se entrambi
  illeggibili; `Delete` rimuove anche `.bak`; file >256 KB rifiutato; ID/path traversal
  rifiutati; `UsedIds/OpenIds/ClosedIds/NewId` conformi.
- **AC-DATA-04** Limite 64 widget con messaggio; `NewId` `w2..w999` poi `w`+8 hex;
  `UsedIds` gestisce `.bak`, `.tmp`, case-insensitive; naming `settings.json`/`settings-<id>.json`.
- **AC-DATA-05** `preferences.json` (schema 1, refresh 5/15/60/180 altrimenti 15,
  checkUpdatesOnStartup) e `language.txt` (codice valido altrimenti `it-IT`) con load/save e
  fallback su errori.
- **AC-DATA-06** `Elements` e `DisplayName`: ordine di default per layout rows/panel, ordine
  personalizzato, elementi nascosti ignorati, nuovi elementi in coda, `MoveElement`,
  `TUTTO`/`VUOTO`/giunzione con `+` nell'ordine fisso, `Name` esplicito prevale.

**Preset, layout, grafici**

- **AC-UI-01** Gli 8 preset hanno chiave, etichetta, layout, elementi e descrizione di §3;
  `Apply` imposta esattamente gli elementi del preset (nessun Disco residuo), nome, e per
  `ai`/`ds` layout `PanelGraph` con `ShowTitle=false`, `PanelOpacity=0.45`; tray, menu e Hub
  usano la stessa fonte; il menu `Preset: Tutto` applica TUTTO (correzione del difetto §10).
- **AC-UI-02** Tutti i 5 layout con config piena e con snapshot parziali: misurabili, altezza
  >0, `Bind` non riduce l'altezza; conteggio grafici esattamente come §4.5; grafici
  rete/disco in auto-scala; `GraphStyle` e `GraphSeconds` propagati; serie condivise fra
  rebuild; 1200 campioni; nessun duplicato su timestamp uguale; `Dispose` idempotente e
  `Bind` post-Dispose inerte.
- **AC-UI-03** I 4 stili producono rendering distinguibili (Area≠Line, Step≠Line, Bars disegna
  anche con 1 campione, Area vuota non disegna); testi e formati di §4.2–§4.7 e §4.11 esatti
  (inclusi `n/d`, `—`, `in attesa…`, `Totale`, `Consumo`, indici/etichette, soglie e colori);
  layout `rows/cards/tiles/panel/panelgraph` rispettano righe/nascondimenti/barre/titoli;
  `ShowSecondary=false` nasconde le righe secondarie previste; `ShowTitle` agisce solo nei
  pannelli; tema chiaro e scuro leggibili.
- **AC-UI-04** Dettagli: pulsanti presenti solo in `panel`/`panelgraph` (5 per widget completo;
  in `panel` senza grafici), nomi accessibili `Dettagli <ELEMENTO>`, tooltip, `Esc` e clic
  fuori chiudono, un solo popup aperto, contenuti e fallback di §4.8; la maschera `DetailKind`
  inviata al sampler corrisponde ai popup aperti (unione) e si azzera alla chiusura.
- **AC-UI-05** Finestra: stile/raggio/padding, posizione iniziale e ripristino multi-monitor
  con clamp, DPI, salvataggio dopo drag/resize (debounce 700 ms), resize manuale 7 px con
  minimi, `Locked`, `Topmost`, `KeepOnDesktop` (owner desktop, blocco minimize, watchdog,
  sopravvivenza a Win+D), `ClickThrough` (nessun clic/menu, tray raggiungibile),
  `SoftwareRender`, materiali e alpha di §4.9, fit 0,2..1 con distribuzione spazio extra e
  crescita solo su modifica; `Adatta` altezza; `Reset position`; `MoveToMonitor`.
- **AC-UI-06** Menu contestuale e menu tray: tutte le voci di §7.4/§7.6, stati checkable
  coerenti, effetti persistiti; `Mostra/nascondi` e `Chiudi questo widget`; `Nuovo widget` con
  8 preset da tray/menu/Hub; click destro disabilitato in HUD.

**Sensori**

- **AC-SENS-01** CPU: prima lettura usage 0; formula delta; nome dal registro con fallback
  `CPU`; clock nominale `~MHz`→`MaxClockSpeed`→power→1000; clock corrente media
  `CallNtPowerInformation` con range 50..20000 e fallback; core via PDH primario/fallback,
  esclusione `_Total`, nomi `Core i`/`G g Core i`, ordine, clamp, lista vuota senza
  `DetailKind.CpuCores`, query chiusa al Reset.
- **AC-SENS-02** RAM: used/total/percent coerenti; velocità SMBIOS tipo 17 con
  `ConfiguredMemoryClockSpeed` prioritario, fallback `Speed`, esclusione `0/0xFFFF`,
  formattazione uguale/diversa (`6000 MT/s`, `4800–6000 MT/s`), stringa vuota su tabella
  assente/malformata; nessun WMI.
- **AC-SENS-03** Disco: read/write PDH, valori non finiti/negativi → 0; volumi fissi solo con
  `Volumes`, nome senza `\`, GiB, ordinamento, cache 5 s, errore per volume isolato; `Available`
  coerente.
- **AC-SENS-04** Rete: filtri (stato, media, loopback, tunnel, Bluetooth, filter driver),
  classificazione fisica/virtuale, scelta max traffico con preferenza fisica, fallback link
  più veloce a traffico 0, sticky <256 KiB/s, nome alias→descrizione→`n/d`, link, baseline
  primo campione, `dt<0.15` senza picchi, lista interfacce solo con `Network`.
- **AC-SENS-05** GPU: NVML caricata solo da percorsi assoluti System32/NVSMI; export e device 0;
  nome/metadati/metriche (util, memoria, VRAM, watt, limite, temp, clock, device count);
  degradazione `GpuMetrics.Empty` senza DLL/driver; valori precedenti mantenuti su errore
  transitorio; engine PDH con parsing `engtype_`, somma, nomi friendly, ordine, clamp, solo con
  `GpuEngines` e GPU disponibile; nessun `DllImport("nvml.dll")`/risoluzione per nome.
- **AC-SENS-06** Servizio: thread dedicato (eventi mai sul thread chiamante/UI); intervallo =
  minimo dei widget visibili; clamp 0,25..10; senza widget dorme (nessun tick); `SetDetails`
  forza tick; dettagli azzerati dopo `None`; `UpdateAi` pubblica subito e `CapturedUtc`
  cresce; `RemoveWidget`; `Stop`/`Dispose` senza thread residui né snapshot; errori di un
  sampler → `Empty`; Start dopo Dispose lancia.

**AI / DeepSeek**

- **AC-AI-01** Endpoint, host, header, query e user-agent esatti per tutti e 5 gli endpoint;
  nessuna chiamata senza segreti; DeepSeek saldo→amount→cost; OpenAI/Anthropic/DeepSeek/log in
  parallelo; scansione log anche senza segreti; segreti illeggibili → prefisso nello `Status`.
- **AC-AI-02** Saldo: contratto §6.3 su fixture valide e malformate (array vuoto, total
  mancante/stringa non numerica/NaN, valuta mancante, `is_available` su radice vs primo
  elemento, `topped_up_balance` presente/assente); `Balance`/`Spent`/`Available`/`Currency`;
  fail-closed senza popolare campi su errore; errore 401/403.
- **AC-AI-03** Uso: validazione fail-closed di `code` (deve essere numerico 0), `data`,
  `biz_data`, `total`/`days`, voci modello/usage, tipi; `REQUEST/PROMPT_CACHE_HIT_TOKEN/
  PROMPT_CACHE_MISS_TOKEN/RESPONSE_TOKEN/PROMPT_TOKEN`; `REQUEST` escluso dai costi; costi con
  `AnyCost` anche a 0; giorni con date duplicate fuse; `REQUEST`-only → 0 token; almeno un dato
  di uso e almeno un costo; errori di auth via `msg`; nessun corpo/ token nei messaggi.
- **AC-AI-04** Parsing: modelli ordinati per token decrescenti, nomi corti (Chat/Reasoner/V4
  Flash/V4 Pro/grezzo), token/richieste/hit/miss/out/costo/percentuali; giorni deduplicati
  crescenti con `Label d/M`; `MonthValue` = somma costi modelli; `Today` = data locale (0 e
  stringa vuota se assente); valuta del saldo vs blocco costi; formattazione `¥/$/€/codice`.
- **AC-AI-05** Verifica token: precheck (vuoto, == API key, <40, caratteri fuori 0x21..0x7E);
  entrambi gli endpoint 2xx + validi; saldo best effort (non decide l'esito, viene segnalato);
  token <80 → messaggio; `VerifyDeepSeekAsync` non lancia; Hub salva solo su `Ok`, campo vuoto =
  mantieni, token == API key rifiutato prima dell'invio, "Cancella" con conferma, indicatori
  `Salvata/Non salvata/Non leggibile`, PasswordBox mai precompilate.
- **AC-AI-06** OpenAI/Anthropic: URL/parametri/header esatti; paginazione max 10 pagine,
  `limit=31`, `has_more`/`next_page`, cursore ripetuto/mancante, limite pagine, errori a metà;
  parsing date (Unix/RFC3339/`yyyy-MM-dd`), importi numero/stringa/`{value}`, scarto
  negativi/non finiti, dedup; mese UTC e settimana oggi−6..oggi UTC; dati parziali mostrati
  con Status; formattazione `0.00 $`; messaggi 401/403.
- **AC-AI-07** Log CLI: radici Codex/Claude; limiti 3000 file/radice, 2 MB coda, profondità 6,
  solo `.jsonl`, skip reparse point, Claude 30 giorni, ordinamento mtime; Codex ultimo
  `token_count.total_token_usage.total_tokens` (payload.type opzionale ma coerente), settimana
  per mtime; Claude somma dei 4 campi usage dei soli assistant (`message.role` o `root.type`);
  cache/prune; nessun contenuto esposto; mappatura su `AiSnapshot` e formattazione `Tokens`;
  `CodexWeekTokens`.
- **AC-AI-08** Budget e refresh: budget OpenAI/Anthropic in `Rimasto` (clamp a 0, formattazione
  Money), `n/d` senza budget/dati; DeepSeek `Rimasto` = saldo e `Token totali` = `n/d`;
  provider vuoto → `Nessun fornitore attivo`; timer 30 s con refresh 5/15/60/180; refresh
  iniziale solo con widget AI/DeepSeek; single-flight; throttle su cambio config; refresh
  manuale (pulsante DS, Hub); `AiUpdated` dopo `UpdateAi`; `Status` ordinato e unito con `·`.
- **AC-AI-09** Segreti: file `HWN1` + DPAPI con entropia di §6.9; round-trip; nessun
  plaintext/`.bak`/copia; manomissione e magic errato rifiutati; `Clear` con sovrascrittura e
  cancellazione; errore di scrittura propagato; reparse point rifiutato; `NormalizeSecret`/
  `NormalizeToken` (virgolette, `{"value":…}`, CRLF, controlli, >8192); compatibilità in
  lettura con un `secrets.dat` creato dalla build C#.

**Sicurezza (test negativi obbligatori)**

- **AC-SEC-01** Policy HTTP: HTTP in chiaro, host errato/suffisso, porta esplicita, userinfo,
  frammento → rifiutati; 3xx non seguito e nessuna seconda richiesta; risposta >4 MB e
  `Content-Length` >4 MB rifiutati; timeout; header auth assente su host diversi; nessun
  cookie/decompressione; user-agent.
- **AC-SEC-02** Nessuna telemetria: suite di test con rete bloccata (o handler finto) dimostra
  che all'avvio senza canale update non parte alcuna richiesta e che con widget senza AI non
  parte alcun refresh; richieste solo per azioni/timer documentati; unica apertura browser =
  URL fisso.
- **AC-SEC-03** WebView locale: build di produzione senza server di sviluppo né listener in
  ascolto; navigazione verso URL remoti bloccata; CSP attiva; comandi IPC solo in allowlist con
  validazione; nessun accesso shell/fs generico dal frontend; nessuna acquisizione automatica
  di token/cookie/sessione; `platform.deepseek.com` apre solo il browser di sistema da
  pulsante.
- **AC-SEC-04** Aggiornamenti: build senza feed/chiave → `IsConfigured=false`, zero richieste;
  manifest valido accettato (tag = version o v+version); versione uguale/inferiore rifiutata;
  manomissione di ogni campo/firma/chiave errata/schema/assetName/URL/host/size/hash/data/
  note/duplicati/sconosciuti → rifiutati; allowlist GitHub e host estranei; redirect manuali
  max 3, cross-host rifiutato senza richiesta all'host estraneo; `size` ai limiti; manifest
  >64 KB; download oltre size/hash errato/Content-Length errato → cleanup totale; progressi
  monotoni e limitati; avvio installer solo da `updates\HWWidgetNextSetup.exe` con
  `--update --wait-pid`; niente `--update-silent`.
- **AC-SEC-05** Installer: `--verify` con payload valido/alterato; installazione in directory
  di test, rollback su errore, hash payload; collegamenti e registro; `--update --wait-pid`
  attende solo il processo installato e conserva autostart/desktop; `--uninstall` con conferma
  rimuove app/collegamenti/Run/Uninstall/segreti/download e lascia `widgets\`; nessuna
  terminazione di processi omonimi di altri percorsi; manifest `asInvoker`.
- **AC-SEC-06** Dati locali e runtime: ID/path traversal, limiti file, import legacy senza
  segreti, autostart solo esplicito, evento istanza senza dati, log senza segreti, NVML solo
  percorsi assoluti, nessun WMI, nessun privilegio admin, nessuna porta in ascolto; `--selftest`
  offline e senza residui; nessun dump in `%TEMP%`.

**Shell, Hub, localizzazione**

- **AC-SHELL-01** Tray: clic sinistro (dopo 280 ms) mostra/nasconde tutti; doppio clic apre
  l'Hub; tasto destro apre il menu completo; tooltip e palloncino HUD; voci e stati coerenti;
  hotkey `Ctrl+Alt+H` con fallback `Ctrl+Shift+H` e stato "non disponibile"; autostart
  HKCU corretto; `ExitAll` libera tray, hotkey, servizi e salva posizioni.
- **AC-SHELL-02** Hub: dimensioni/minimi/comportamento finestra; sidebar e navigazione;
  pagina Aggiungi (8 preset, Crea); pagina widget (tutte le sezioni, slider, combo, switch,
  color picker, budget, ordine, monitor); pagina app (lingua, chiavi, intervallo refresh,
  aggiornamenti, avvio, manutenzione, widget chiusi, informazioni); modifiche live persistite;
  nessuna ricostruzione per modifiche proprie; ricostruzione su navigazione/aggiunta/chiusura/
  lingua/modifiche esterne; `Esc`; focus/scroll; limite 64; cambio lingua applicato a Hub e
  widget; chiusura del widget corrente → navigazione coerente.
- **AC-SHELL-03** Localizzazione: 14 lingue elencate; 143 voci del catalogo caricate (o
  equivalente documentato); fallback lingua corrente → `en-GB` → `it-IT` → chiave/sorgente;
  `en-US` → `en-GB`; `ar-SA` RTL; `language.txt` persistito; cambio lingua immediato; le nuove
  stringhe della riscrittura non devono rompere il fallback né inventare traduzioni.

**Qualità, parità, consegna**

- **AC-QA-01** Suite offline Rust equivalente ai gruppi C# (`CoreTests`, `SecretTests`,
  `Network`, `Localization`, `LegacyImport`, `AiTests`, `SensorTests`, `WidgetTests`, `HubTests`,
  `UpdateTests`, `SelfTestRunner`, smoke UI): niente rete/registro/chiavi reali; uso di
  fixture, handler finti, directory temporanee; esito 100% verde e deterministico.
- **AC-QA-02** Prestazioni e reattività: nessun campionamento sul thread UI; il thread sensori
  senza dettagli resta nell'ordine di grandezza della build C# (misura registrata in
  `docs/VERIFICA.md`: ~1,25 ms/tick, avvio ~1,1–1,3 s); nessun busy-wait a vuoto; nessuna
  ricostruzione della vista se non per resize/cambio struttura; UI aggiornata a
  `IntervalSeconds`; confronto misurato con la build C# sulla stessa macchina, senza
  regressione evidente.
- **AC-QA-03** Artefatti: build Release Windows x64 avviabile, installer per-utente funzionante;
  documentati i prerequisiti runtime (WebView2 su Windows 10/11); nessuna dipendenza di rete
  a runtime; versione 2.0.0; file di dati e rollback compatibili (§AC-DATA-01/AC-AI-09) o
  migrazione esplicita documentata e approvata.
- **AC-QA-04** Documentazione di consegna: specifica, architettura Rust/Tauri, sicurezza,
  verifica (comandi/risultati/misure), README aggiornato; matrice di tracciabilità §9.2
  compilata; rischi residui dichiarati (API interne DeepSeek, chiavi admin, DPAPI same-user,
  firma Authenticode, canale update spento di default, quota di traduzioni).

### 9.2 Matrice di tracciabilità test C# → Rust

| Gruppo C# | Contenuto chiave | Criteri |
|---|---|---|
| `CoreTests` | config/sanitize, store, segreti DPAPI, preferenze, ID, NetworkPolicy, localizzazione, formati, palette, legacy import, self-test | AC-DATA-01..06, AC-AI-09, AC-SEC-01, AC-CLI-04/05, AC-SHELL-03, AC-QA-01 |
| `AiTests` | saldo, validazione/parsing DeepSeek, verify token, OpenAI/Anthropic, paginazione, log scanner, header/redirect, segreti | AC-AI-01..09, AC-SEC-01/02 |
| `SensorTests` | CPU/core, RAM/SMBIOS, disco/volumi, rete, GPU/engine, servizio e dettagli, fixture native | AC-SENS-01..06 |
| `WidgetTests` | serie/Sparkline, 5 layout, fit, grafici/AI/DeepSeek, dettagli, accessibilità, screenshot | AC-UI-01..06 |
| `HubTests` | tema/validazione, opzioni, struttura Hub, pagine, chiavi, slider, navigazione, accessibilità | AC-SHELL-02/03, AC-UI-03, AC-AI-05/08 |
| `UpdateTests` | manifest, firma, allowlist, downgrade, feed, download, redirect, hash/size, canale spento | AC-SEC-04 |
| `OfflineSelfTest` | controlli incorporati | AC-CLI-04 |
| `UiSmokeTests`/`docs/VERIFICA.md` | avvio reale, screenshot, misure | AC-UI-03/04/05, AC-QA-02 |

### 9.3 Verifiche manuali minime (smoke)

1. Avvio pulito con `--data-dir` temporanea: tray + widget TUTTO in alto a destra; nessun file
   in `%APPDATA%\HWWidget`; `widgets\settings.json` creato.
2. Aggiungere un widget per ciascun preset; verificare layout, elementi, nome, posizione
   indipendente; chiudere e riaprire dall'Hub; riavviare e verificare ripristino.
3. Trascinare/ridimensionare, bloccare, spostare su altro monitor, riavviare; `Adatta`.
4. Win+D con `Tieni sul desktop` attivo; HUD con hotkey e tray; uscita HUD; click-through;
   verifica che il tray resti cliccabile e il menu widget non compaia in HUD.
5. Aprire tutti i popup dettagli in `panelgraph`; verificare core/engine/volumi/interfacce e
   assenza di campionamenti pesanti a popup chiusi (osservazione CPU).
6. Inserire chiavi in Hub (o fixture), verificare saldo/uso DeepSeek, costi OpenAI/Anthropic,
   token Codex/Claude, budget, refresh manuale e intervallo; token errato/scaduto → nessun
   salvataggio; cancellazione chiavi → file assente e UI "Non salvata".
7. Aggiornamenti: build senza feed → avviso e nessuna richiesta; con feed+chiave di test →
   manifest valido accettato, manomesso rifiutato, download verificato e annullabile.
8. Disinstallazione: conferma, rimozione app/link/Run/Uninstall/`secrets.dat`/`updates`, widget
   settings intatti.

---

## 10. Comportamenti "as-built", difetti noti e decisioni per la riscrittura

Questa sezione elenca scostamenti e punti da decidere esplicitamente con il lead. La
riscrittura **non deve replicare i difetti** segnati come tali; per gli altri la parità è la
scelta predefinita.

| # | Comportamento as-built | Impatto | Decisione raccomandata |
|---|---|---|---|
| 1 | Menu contestuale `Preset: Tutto` chiama `ApplyMenuPreset("")`; `WidgetPresets.Find("")` non trova il preset con chiave `null` → **no-op**. | Difetto funzionale | Correggere: `Tutto` deve applicare il preset TUTTO (elementi `net,cpu,gpu,ram,disk`, layout `Rows`, nome? vedi #2). |
| 2 | `ApplyMenuPreset` non imposta il nome e per `ai`/`ds` cambia solo il layout; `WidgetPresets.Apply` (tray/Hub/creazione) imposta `Name`, `ShowTitle`, `PanelOpacity`. | Incoerenza tray/Hub/menu | Unificare su `Apply` (nome = etichetta, elementi esatti, `ai`/`ds` → `ShowTitle=false`, `PanelOpacity=0.45`) oppure documentare che il menu non rinomina. Consigliato: unificare su `Apply`, ma senza sovrascrivere un nome personalizzato se si vuole preservarlo (decisione di prodotto). |
| 3 | Budget mensile DeepSeek modificabile in Hub ma **non usato** nel blocco AI: `Rimasto` DeepSeek = saldo, `Consumato` = speso storico, `Token totali` = `n/d`. Solo i budget OpenAI/Anthropic producono `budget − speso`. | Funzionale/UX | Decidere: (a) parità esatta (documentare che il budget DeepSeek è solo un promemoria), oppure (b) usare anche il budget DeepSeek per un secondo valore "budget rimasto". Se si sceglie (b), aggiornare testi/test e non rompere i test di parità. |
| 4 | `GraphSecondsOptions` include `120` (2 minuti), ma né il menu né l'Hub lo espongono (30/60/180/300/600). | Cosmetico | Mantenere l'accettazione di 120 in config per compatibilità; decidere se aggiungerlo alla UI. |
| 5 | Layout `panel` (senza grafici) mostra comunque il grafico giornaliero DeepSeek quando `ds` è visibile (`GraphCount` = 1). | Grafico | Parità: mantenere (il grafico DeepSeek fa parte del blocco, non dei grafici metrici). |
| 6 | `MetricLine.AutoScale` esiste ma non è usato: l'auto-scala dipende da layout/riga (tabella §4.2–§4.5). | Interno | Implementare la tabella, ignorare il flag. |
| 7 | `ShowTitle` ha effetto solo in `panel`/`panelgraph`; nelle altre viste è persistito ma ignorato. | UI | Parità; l'Hub potrebbe mostrarlo solo per i layout pannello (miglioramento UX facoltativo). |
| 8 | Il refresh DeepSeek parte se `ShowAi || ShowDeepSeek`, anche se `aiProviders` è vuota (nessun fornitore mostrato) e anche per finestre nascoste. | Rete | Parità per i test; valutare in futuro di non interrogare provider non selezionati, ma è un cambio di comportamento. |
| 9 | `ds` in `panel`/`panelgraph` non è racchiuso nella card di sezione (usa sotto-card proprie), a differenza degli altri elementi. | Visivo | Parità visiva. |
| 10 | Dettagli popup disponibili **solo** in `panel`/`panelgraph`; in `rows`/`cards`/`tiles` non c'è accesso ai dettagli. | UX | Parità. |
| 11 | Colore custom `net`/`disk` unifica down/up (o read/write) e in `panel` unifica anche la coppia; colore custom `cpu`/`gpu`/`ram` colora tutte le righe del misuratore, non solo la principale. | Visivo | Parità. |
| 12 | `ShowSecondary=false`: in `rows` toglie watt GPU e velocità RAM (lascia frequenza CPU, upload e scrittura); in `tiles` toglie watt GPU e velocità RAM; in `cards`/`panel` riduce le righe/sezioni secondarie previste. | UI | Parità esatta (test). |
| 13 | `Tiles`: barra di rete = `down×8/link` (scala tale per cui 1/8 del link riempie la barra), non `down/link`. | Visivo | Parità esatta (test). |
| 14 | Tema chiaro/scuro: `Palette.For(System)` legge il registro; una modifica del tema di sistema non è osservata live (si applica al prossimo rebuild/avvio). | UX | Parità; osservazione live facoltativa. |
| 15 | Localizzazione: catalogo 143 voci; molte stringhe Hub/sicurezza ricadono su italiano (o inglese storico); i messaggi di stato/errore AI sono in italiano hardcoded e non tradotti. | i18n | Parità del fallback; per la riscrittura, portare il catalogo e aggiungere le nuove voci senza tradurre automaticamente. Decidere se i messaggi AI restano in italiano. |
| 16 | Tray: il clic sinistro è ritardato di 280 ms per distinguerlo dal doppio clic. | UX | Parità. |
| 17 | Errore di lettura di un file di configurazione: fallback a `.bak`; se anche questo manca/corrotto → configurazione default, senza avviso UI. | Dati | Parità; facoltativo segnalare in log. |
| 18 | `Delete()` esiste ma non è esposto dall'Hub (i widget si chiudono, non si cancellano). | Funzionale | Parità; eventuale "elimina" esplicito in futuro. |
| 19 | Aggiornamenti spenti di default nella build consegnata; nessuna richiesta di rete. | Sicurezza | Parità obbligatoria: mantenere spento finché non si configurano feed+chiave. |
| 20 | `--help` e i flag: `--legacy-dir` è confrontato case-sensitive; `--data-dir` no. | CLI | Rendere tutti case-insensitive (miglioramento compatibile). |
| 21 | L'Hub è `ResizeMode=NoResize`, ma la title bar massimizza con doppio clic (dentro l'area di lavoro). | UX | Parità. |
| 22 | `error.log` registra tipo/messaggio/stack dell'eccezione: se un'eccezione imprevista contenesse un segreto, finirebbe nel log. | Sicurezza | Nella riscrittura: redigere/non loggare valori sensibili; mantenere il limite 256 KB. |
| 23 | `SettingsStore`/`WidgetConfig` accettano valori enum come stringhe case-insensitive e (via converter) eventuali interi; i valori fuori dominio vengono normalizzati. | Compatibilità | Accettare in lettura le forme canoniche; normalizzare qualsiasi valore non valido ai default. |
| 24 | Il caricamento di `secrets.dat` usa il SID dell'utente e la stessa entropia; se il profilo cambia il file è illeggibile (nessun backup). | Dati | Documentare; la riscrittura deve riprodurre lo schema esatto per la compatibilità. |
| 25 | `--help`: il raw string C# raddoppia i backslash nei percorsi (`%LOCALAPPDATA%\\HWWidgetNext`). | Cosmetico | Stampare i percorsi con un solo backslash; non è un requisito di parità byte-a-byte. |

**Rischi aperti da sottoporre al lead**:

1. **Compatibilità dati/segreti**: mantenere `settings*.json` schema 2 e `secrets.dat`
   (`HWN1` + DPAPI/entropia) leggibili/scrivibili è il modo per non perdere configurazioni e
   chiavi degli utenti esistenti. Se la riscrittura usa un formato nuovo, serve una migrazione
   one-shot esplicita e testata, con consenso dell'utente.
2. **Tauri/WebView2**: introduce il prerequisito runtime WebView2 (presente su Windows 11) e
   una superficie IPC/WebView che in WPF non esisteva; i vincoli §8.3 sono la mitigazione.
3. **API interne DeepSeek** non ufficiali (`platform.deepseek.com/api/v0/...`): possono
   cambiare; il fail-closed mostra `n/d`. Non esiste API pubblica per token/costi/cache.
4. **Budget DeepSeek** e **preset Tutto** sono i due scostamenti funzionali più visibili da
   decidere prima di implementare i test di parità.
5. **Prestazioni**: il target è "non regressione" misurata; il sampler nativo e il rendering
   del grafico sono i punti a rischio in Tauri (canvas/svg vs disegno diretto).
6. **Firma Authenticode assente** e **canale update spento** restano invariati; la sicurezza
   degli update dipende dalla chiave privata P-256 (fuori dal repository).

---

## Appendice A — Mappa sorgenti → specifica

| Sorgente | Contenuto | Sezioni |
|---|---|---|
| `Models/WidgetConfig.cs`, `WidgetPresets.cs` | schema 2, sanitize, preset | §2, §3 |
| `Models/Metrics.cs`, `AiModels.cs` | snapshot, metriche, modelli AI | §4, §5, §6 |
| `Infrastructure/JsonIO.cs`, `SettingsStore.cs`, `SecretStore.cs`, `Dpapi.cs` | atomica, preferenze, DPAPI | §2, §6.9 |
| `AppPaths.cs`, `Program.cs` | percorsi, CLI, avvio, istanza singola | §2.1, §7.1–7.3 |
| `Services/Sensors/*` | fonti native e servizio | §5 |
| `Services/AiService.cs`, `DeepSeekService.cs`, `Ai/*` | endpoint, parser, verifica, log, costi | §6 |
| `Services/LegacyConfigImporter.cs`, `OfflineSelfTest.cs`, `StartupService.cs`, `LocalizationService.cs` | import, self-test, autostart, lingua | §2.4, §7, §9 |
| `Ui/WidgetView.cs`, `WidgetParts/*`, `Sparkline.cs`, `WidgetSeries.cs`, `Fx.cs` | layout, grafici, formati | §4 |
| `Ui/WidgetWindow.xaml(.cs)`, `Backdrop.cs`, `AppController.cs`, `TrayIcon.cs` | finestra, materiali, shell, tray, hotkey | §4.9, §7 |
| `Ui/ControlHub.cs`, `HubParts/*`, `HubTheme.cs` | Hub e pagine | §7.7 |
| `Security/NetworkPolicy.cs`, `UpdateManifest.cs`, `UpdateVerifier.cs`, `UpdatePolicy.cs`, `UpdateService.cs`, `Ui/UpdateWindow.cs` | politica HTTP, manifest, verifica, download | §6.2, §7.8, §8 |
| `src/HWWidgetNext.Setup/*` | installer | §7.9, §8.4 |
