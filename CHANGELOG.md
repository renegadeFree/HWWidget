# Changelog — HW Widget Next

## 2.8.1 — 1º gennaio 2027

### Corretto

- **DeepSeek — grafico «Consumo» vuoto al cambio di mese/anno**: il portale restituisce
  i giorni di **tutto il mese** (anche quelli futuri, a zero) e il grafico prendeva gli
  ultimi 7 elementi: il 1º gennaio erano il 25–31 gennaio (tutti a zero) e i giorni di
  dicembre non venivano richiesti. Ora:
  - il backend (`ai/deepseek.rs`) restituisce in `days` solo gli **ultimi 7 giorni
    locali fino a oggi** (oggi incluso), scartando i giorni futuri;
  - se la finestra attraversa il mese/anno precedente (giorni 1–6 del mese), chiede
    anche `usage/amount` e `usage/cost` del mese precedente (timeout 20 s,
    **best-effort**: un errore non invalida l'uso del mese corrente) e li usa solo per
    il grafico; «Oggi», «Mese», modelli e saldo restano del mese corrente. Il 1º
    gennaio 2027 → 26/12–31/12/2026 + 1/1/2027;
  - il totale del grafico («Totale …»), l'aria-label e la sparkline dei canali
    dell'Hub usano gli stessi 7 giorni.
- **Verificato**: 84 test (2 nuovi: finestra ultimi 7 giorni con esclusione dei giorni
  futuri; attraversamento anno con dicembre 2026 + 1/1/2027 e fallback best-effort),
  selftest 13/13; probe con dati reali al 1º gennaio 2027: `days` = 26/12, 27/12, 28/12,
  29/12, 30/12, 31/12, 1/1 con token/costi reali, «Oggi»/«Mese» = `$6,03` (solo 1/1),
  modelli solo `deepseek-flash`; widget con grafico a 7 barre e «Totale 3,1G»,
  screenshot `widget-deepseek-capodanno.png`; build `c4786dadaa75…` (5.331.968 byte).
- **Aggiornamento reale 2.8.0 → 2.8.1 (GitHub) e profilo reale 2.8.1**: la 2.8.0
  installata (`39c0f5dc…`, 5.327.872 byte) avviata sul profilo reale; dopo ~211 s di
  monitoraggio l'exe era ancora 2.8.0; riavviata l'app (CDP temporaneo per ispezionare lo
  stato) entro ~14 s risulta **2.8.1** con exe `c4786dadaa75…` (5.331.968 byte) e
  `HWWidgetRs.old.exe` assente. Profilo reale intatto: `main` 326×998 `locked=true`
  `clickThrough=false` `panelgraph` offset (17,16); `w4` 322×450 `locked=true`
  `clickThrough=false` `panelgraph` offset (357,18); `w2/w3/w5` chiusi;
  `aiRefreshMinutes=5`, `autoUpdate=true`, `widgetCornerRadius=-1`; `bootstrap.version="2.8.1"`.
  Sul profilo reale 2.8.1: `get_ai` → `usageOk=true`, `usageStale=false`, `status=""`,
  «Oggi»/«Mese» = `$6,11`, modelli `deepseek-flash`, `days` =
  `2026-12-26 … 2026-12-31, 2027-01-01`; widget `w4`: «Totale 3,1G», `aria-label`
  «Consumo DeepSeek: 3,1G token negli ultimi 7 giorni», grafico a 7 barre
  (26/12…1/1); screenshot `widget-deepseek-capodanno-reale.png`.
- **Vetrina GitHub aggiornata alla 2.8.1**: README con badge `2.8.1` / 84 test e sezione
  «Correzioni 2.8.1»; immagini `docs/showcase/` ricatturate dalla 2.8.1 (Hub, widget
  `TUTTO`/`Deepseek` con il grafico corretto, Plancia scura e chiara, Aspetto
  chiaro, editor con angoli); `social-preview.png` rigenerata con il nuovo hero e badge
  `2.8.1`.
- Dettagli in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.8.0 — 31 dicembre 2026

### Novità

- **Angoli arrotondati dei widget adattivi (Windhawk/Windows)** — il pannello CSS del
  widget aveva il raggio fisso a 12 px mentre Windhawk `custom-corner-radius` (mod
  `custom-corner-radius` v1.4, `radius=20`, `smallRadius=4`) arrotonda il **vetro DWM** a
  20 px: si vedevano due archi (bordo del pannello dentro il vetro). Ora il pannello
  disegna lo stesso raggio del vetro (`--wv-radius`) e la finestra riceve la preferenza
  DWM corrispondente (`ROUND` / `ROUNDSMALL` / `DONOTROUND`):
  - **rilevamento automatico** (`corners.rs`): processo `windhawk.exe` +
    `%ProgramData%\Windhawk\userprofile.json` (mod non disabilitato) + registro
    `HKLM\SOFTWARE\Windhawk\Engine\Mods\custom-corner-radius\Settings` (`radius`,
    `smallRadius`, `perCornerRadius` → massimo dei quattro come il mod, `excludedPrograms`
    → fallback Windows). Senza Windhawk: default Windows 11 (8/4). In sola lettura, nessun
    privilegio richiesto; il watcher ricontrolla ogni 2 s, aggiorna `AppState.corner_profile`,
    emette `corner-profile-changed` e riapplica la preferenza DWM a widget e popup.
  - **opzione globale** in **Hub → Aspetto → Angoli dei widget**: «Automatico (N px)» (default:
    segue Windhawk/Windows e si aggiorna quando cambi la stondatura, senza riavviare) oppure
    «Personalizzato» con slider 0–40 px; sotto, la riga «Rilevato: Windhawk · raggio 20 px
    (piccolo 4 px)» e un avviso se il valore scelto non combacia col vetro.
  - **override per singolo widget**: menu contestuale → **Angoli arrotondati** (Come globale
    (N px), Arrotondato (N px), Piccolo (N px), Squadrato (0 px)) e **Hub → editor →
    Comportamento → Angoli arrotondati** (interruttore «Come il globale (N px)» + slider
    «Raggio angoli» 0–40 px, con avviso). Nuovi campi: `WidgetConfig.cornerRadius`
    (`null` = come globale, 0..40 = override; default `null`), `Preferences.widgetCornerRadius`
    (`-1` = automatico, 0..40 = manuale; default `-1`). Config e preferenze esistenti
    restano valide senza migrazione.
  - **popup del sottomenu**: è una finestra a sé e riceve lo stesso raggio del widget
    proprietario (`submenu_open` → `cornerRadius`; `submenu_fit` imposta la preferenza DWM;
    `submenu.js` imposta `--wv-radius`). Anche campione Aspetto, palco e anteprime usano lo
    stesso raggio.
  - **limiti dichiarati**: DWM sa fare solo 0, `smallRadius` o `radius`; valori
    personalizzati diversi da questi arrotondano il pannello ma il vetro resta al raggio
    DWM più vicino (l'Hub avvisa). `perCornerRadius` non è replicato per angolo (si usa il
    massimo). `SetWindowRgn` non ritaglia la composizione WebView2 (provato: angolo
    quadrato). Solo Windows.

### Verificato

- **Test**: `cargo test --bin hwwidget` → **82 test** (5 nuovi in `corners`: priorità/limiti
  del raggio effettivo, preferenza DWM per 0/4/20/8, `perCornerRadius`, esclusione
  eseguibile, serializzazione; più `cornerRadius` in `WidgetConfig` e `widgetCornerRadius`
  in `Preferences`); selftest 13/13.
- **Probe 2.8.0** (copia del profilo reale in `%TEMP%\hw-280-probe`, CDP temporaneo):
  rilevato `{radius:20, smallRadius:4, source:"windhawk"}`; widget `w4`/`main` con
  `--wv-radius: 20px`, `border-radius` 20 px e DWM attr 33 = 2 (ROUND) → angolo singolo e
  pulito (prima doppio arco 12/20). Hub → Aspetto: select «Automatico (20 px)», riga
  «Rilevato: Windhawk · raggio 20 px (piccolo 4 px)», campione a 20 px.
- **Globale**: «Personalizzato» parte da 20 → slider a 0 → `preferences.json`
  `widgetCornerRadius=0`, `w4` e `main` con CSS 0 px e DWM attr 33 = 1 (DONOTROUND),
  angolo squadrato pulito; «Ripristina aspetto» → `widgetCornerRadius=-1`, tutto torna a
  20 px / attr 2. Valore manuale 12: CSS 12 px, attr 2 (vetro 20), avviso mostrato
  («…a 12 px il pannello si arrotonda a 12 px mentre il vetro resta a 20 px»).
- **Per widget**: editor `w4` → interruttore «Come il globale (20 px)» spento → override
  20 (`cornerRadius: 20`); slider a 4 → `w4` CSS 4 px, attr 33 = 3 (ROUNDSMALL → 4 px),
  `main` resta 20 px / attr 2; slider a 10 → avviso «…il vetro resta a 4 px»; interruttore
  riacceso → `cornerRadius: null`, `w4` torna 20 px / attr 2. Menu contestuale `w4`:
  gruppo «Angoli arrotondati» con le 4 voci e check sulla voce attiva; scelta «Squadrato
  (0 px)» dal popup → `cornerRadius: 0`, `w4` CSS 0 px / attr 1, popup con CSS 0 px e
  attr 1; «Come globale (20 px)» → di nuovo 20 px / attr 2, popup CSS 20 px / attr 2.
- **Watcher live**: simulata la disattivazione/riattivazione del mod cambiando solo
  `userprofile.json` in un `ProgramData` temporaneo del probe (non il Windhawk reale):
  entro 2–3,6 s il profilo passa da `windhawk 20/4` a `windows 8/4` e ritorna; il widget
  aggiorna `--wv-radius` 20 → 8 → 20 px, l'Hub aggiorna «Rilevato: Windows · raggio 8 px»,
  select «Automatico (8 px)», campione e etichette dell'editor («Come il globale (8 px)»).
  Il cambio del valore `radius` in Windhawk non è stato eseguito sul sistema reale
  (richiede privilegi amministrativi per scrivere HKLM); il percorso di lettura è lo
  stesso registro usato da Windhawk (valori 20/4 rilevati) e il watcher è lo stesso.
- **Limiti delle prove**: il riquadro «Rilevato» è stato letto dal DOM e dagli screenshot;
  la modifica del Windhawk reale (20 → altro valore) va verificata quando l'utente cambia
  la stondatura. I valori personalizzati diversi da 0/4/20 sono verificati solo come
  pannello CSS + preferenza DWM (mismatch voluto e segnalato).
- **Aggiornamento reale 2.7.0 → 2.8.0 (GitHub) e profilo reale 2.8.0**: la 2.7.0
  installata (`ea68e255…`, 5.306.880 byte) avviata sul profilo reale; dopo ~140 s di
  monitoraggio l'exe era ancora 2.7.0, poi (riavvio con CDP temporaneo per ispezionare
  lo stato) entro ~16 s l'app risulta **2.8.0** con exe installato `39c0f5dc…`
  (5.327.872 byte) e `HWWidgetRs.old.exe` assente. Profilo reale: `main` 326×998
  `locked=true` `clickThrough=false` `panelgraph` offset (17,16); `w4` 322×450
  `locked=true` `clickThrough=false` `panelgraph` offset (357,18); `w2/w3/w5` chiusi;
  `bootstrap.version="2.8.0"`, `cornerProfile={radius:20, smallRadius:4,
  source:"windhawk"}`, `prefs.widgetCornerRadius=-1`, `widgets[].cornerRadius=null`;
  entrambi i widget reali con `--wv-radius: 20px`, `border-radius: 20px` e DWM attr 33
  = 2 (ROUND). Catture dal profilo reale: `widget-angoli-20-reale.png` (i due widget
  reali con angoli puliti a 20 px), `hub-aspetto-angoli-reale.png` (Hub → Aspetto →
  «Angoli dei widget»: «Automatico (20 px)», «Rilevato: Windhawk · raggio 20 px
  (piccolo 4 px)», footer `v2.8.0`).
### Documentazione e vetrina GitHub

- **Vetrina del repository aggiornata**: nuovo [README](README.md) con le immagini della
  2.8.0 (`docs/showcase/`), la sezione «Angoli arrotondati adattivi» e la tabella delle
  funzionalità aggiornata; ramo predefinito del repository portato a
  `fork/hwwidget-next` (la versione classica .NET resta su `main`, con un avviso in testa
  al vecchio README); descrizione e topic del repository aggiornati; note della release
  `v2.8.0` con anteprime; immagine social `docs/showcase/social-preview.png` (1280×640)
  pronta per le impostazioni GitHub del repository.
- Catture della vetrina: Hub → Plancia (scura e chiara), Widget/editor, Aggiungi, Aspetto
  (scura e chiara), AI & provider, Impostazioni; widget reali `TUTTO` e `Deepseek` a 20 px;
  confronto angoli, menu «Angoli arrotondati» e editor. Le schermate dell'Hub sono tratte
  dal profilo reale 2.8.0 (le varianti chiare e la Plancia «pulita» da una copia del
  profilo in `%TEMP%` con i widget nascosti rimossi e il solo tema cambiato).
- Dettagli in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.7.0 — 30 dicembre 2026

### Corretto

- **DeepSeek: dopo qualche minuto restava solo il saldo** — causa: l'endpoint
  `platform.deepseek.com/api/v0/usage/cost` è lento a intermittenza (misurati 21,6–39,3 s;
  `amount` 1–4 s, saldo rapido). Il client HTTP aveva un timeout unico di 20 s: quando il
  costo lo superava, il refresh ogni `aiRefreshMinutes` (5 min nella config dell'utente)
  falliva con «timeout della richiesta (20 s)»; lo snapshot veniva ricreato da zero e
  l'uso (modelli, oggi/mese, grafico) spariva, lasciando solo il saldo e l'hint generico
  «token di utilizzo non impostato o non valido». Ora:
  - **timeout dedicato di 90 s** per `usage/amount` e `usage/cost` (`http::USAGE_TIMEOUT_SECS`,
    `http::get_with_timeout`); le altre chiamate AI restano a 20 s;
  - **l'ultima lettura d'uso riuscita non viene più persa**: `ai_task::merge_stale_usage`
    conserva modelli, giorni, oggi/mese, la marca `usageStale=true` e `usageFetchedUtc`,
    aggiornando saldo e messaggio del tentativo. Il widget mostra i dati con l'avviso
    «<motivo> · dati non aggiornati · ultimo aggiornamento HH:mm» (es. «timeout della
    richiesta (90 s)», «token di utilizzo non valido o scaduto: riprendilo da
    platform.deepseek.com.»); l'Hub mostra «Dati uso non aggiornati (HH:mm)» e classifica
    correttamente timeout/HTTP come errore;
  - **retry rapido con backoff** dopo errori transitori: 20, 40, 80, 160, 320, 640 s, al
    massimo l'intervallo configurato (`ai_fail_streak`, `retry_delay_secs`); gli errori di
    credenziali (token scaduto/non valido, API key non valida) non fanno retry rapido e
    restano segnalati finché il token non viene reincollato in Hub → AI & provider (che
    salva e forza subito un refresh). `clear_secrets` azzera lo streak.
  - Se manca l'uso, l'hint mostra il messaggio reale (`DeepSeek uso: ...`) invece del
    generico «token di utilizzo non impostato o non valido».
- **Diagnosi (profilo reale, 2.6.0)**: con `aiRefreshMinutes=5` il refresh delle 22:07 è
  riuscito al limite (~20 s) e quello delle 22:12 in ~10 s; misure dirette dell'endpoint:
  21,6 / 39,3 / 27,0 / 33,6 s su 4 chiamate consecutive tra 22:04 e 22:05 (poi 2–3,5 s
  alle 22:13), `amount` 0,5–4,1 s, saldo 200 in ~1 s. Con il timeout di 20 s i refresh
  lenti fallivano e azzeravano l'uso → sintomo «dopo tot minuti solo il saldo».

### Verifiche

- 76 test Rust (7 nuovi in `ai_task`: merge stale con saldo nuovo/messaggio, ripetuti
  fallimenti mantengono l'ora originale, successo sostituisce lo stale, fallimento senza
  uso precedente, nessun uso vecchio senza segreti DeepSeek, backoff 20→300 s con cap
  all'intervallo, errori auth senza retry rapido) + selftest 13/13; build 2.7.0:
  `HWWidgetRs.exe` 5.306.880 byte, SHA-256 `ea68e255…`.
- Probe (`%TEMP%\hw-270-probe`, copia del profilo reale 2.6.0): prima lettura riuscita in
  ~40 s (il `cost` lento non fa più fallire); token d'uso sostituito con uno non valido →
  refresh: saldo nuovo `$13,73`, uso conservato (`usageOk=true`, `usageStale=true`,
  oggi `$6,13`, mese `$17,95`, 2 modelli, 31 giorni, `usageFetchedUtc` precedente),
  status «DeepSeek uso: token di utilizzo non valido o scaduto…»; widget con tutti i dati
  e hint «… · dati non aggiornati · ultimo aggiornamento 22:26», grafico visibile;
  Hub «DeepSeek — Dati uso non aggiornati (22:26)»; nessun retry rapido su errore auth
  (stato invariato dopo 25 s); ripristinato il token → refresh fresco (`usageStale=false`).
- Errore transitorio (secrets corrotto): refresh → uso conservato + stale, saldo non
  letto; ripristinato secrets → retry automatico (senza refresh manuale) riuscito ~22 s
  dopo il fallimento (recupero osservato a +31 s dal ripristino); hint del widget
  «dati non aggiornati · ultimo aggiornamento 22:23 · saldo non letto: …».
- **Aggiornamento reale 2.6.0 → 2.7.0 (GitHub) e profilo reale 2.7.0**: la 2.6.0
  installata (`72d627c1…`, 5.303.296 byte) avviata sul profilo reale passa a `ea68e255…`
  (5.306.880 byte); il download/installazione ha richiesto più tempo del consueto (~90 s:
  a ~85 s dall'avvio l'exe era ancora 2.6.0, subito dopo 2.7.0), `HWWidgetRs.old.exe`
  rimosso. Profilo reale: `main` 326×998 `locked=true`, `clickThrough=false`,
  `panelgraph`, offset (17,16); `w4` `locked=true`, `clickThrough=false`,
  `panelgraph`, offset (361,17) (dimensioni rilevate 322×450 durante la verifica);
  `w2/w3/w5` chiusi; `aiRefreshMinutes=5`, `autoUpdate=true`. Sul profilo reale 2.7.0:
  prima lettura AI riuscita in ~35 s con `usageOk=true`, `usageStale=false`,
  `status=""`, saldo `$13,70`, 2 modelli, 31 giorni, hint nascosto, righe
  `deepseek-flash`/`V4 Pro` e grafico «Consumo» visibili (oggi `$6,18`, mese `$18,00`);
  refresh manuale completato in ~25 s con `usageOk=true`, `usageStale=false`, `status=""`,
  saldo `$13,70`, oggi `$6,20`, mese `$18,02`, 2 modelli, 31 giorni.
- Dettagli in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.6.0 — 30 dicembre 2026

### Corretto

- **Bordo arancione attorno al widget al clic**: il sottile bordo accento che Windows
  disegnava attorno al widget cliccato (arancione `#F7630C` su questo PC) non compare più.
  La finestra del widget non ha più i bit di cornice (`WS_CAPTION`, `WS_THICKFRAME`,
  `WS_SYSMENU`, `WS_MINIMIZEBOX`, `WS_MAXIMIZEBOX`): `native_win::set_widget_styles` li
  rimuove (`WS_FRAME_BITS`) lasciando stile `WS_VISIBLE|WS_CLIPSIBLINGS`,
  `WS_EX_TOOLWINDOW|NOACTIVATE` e il chrome DWM (angoli arrotondati invariati). Il clic,
  il focus sulla WebView2, il menu e il tasto destro funzionano come prima. Anche il popup
  del sottomenu nasce senza cornice e non mostra il bordo.
- **Sottomenu del menu contestuale**: Layout, Grafica, Tema e Posizione non si
  sovrappongono più al menu principale. Si aprono in una finestra popup separata
  (`widget-submenu`, `rust/ui/submenu.html` + `submenu.js`), trasparente, senza cornice e
  sempre in primo piano, ancorata al bordo del menu: a destra se c'è spazio nell'area di
  lavoro, altrimenti a sinistra, con clamp ai bordi; verticalmente allineata alla riga del
  gruppo. Una sola finestra popup riusata; il widget resta proprietario delle azioni (il
  popup invia l'indice scelto e il widget esegue la stessa azione del proprio modello di
  menu). Il popup segnala focus/blur (`submenu_focus`, `submenu_has_focus`) così il blur
  del widget dovuto al popup non chiude il menu; si chiude con la scelta, un clic fuori,
  `Esc` quando ha il focus, o la chiusura del menu. Aperture e chiusure sono ordinate con
  un numero di sequenza (`seq`). In HUD l'hook (`hud_menu.rs`) riconosce il rettangolo del
  popup (`submenu_contains`): un clic al suo interno non viene trattato come «fuori dal
  menu». Nuovi comandi Tauri: `submenu_open`, `submenu_state`, `submenu_fit`,
  `submenu_pick`, `submenu_hover`, `submenu_focus`, `submenu_has_focus`,
  `submenu_dismiss`, `submenu_close`; eventi `submenu-set`, `submenu-pick`,
  `submenu-hover`, `submenu-focus`, `submenu-dismiss`.
- **Resize dei widget sbloccati**: la finestra è ora sempre non ridimensionabile a livello
  di sistema (`resizable(false)`) — necessaria per non avere i bit di cornice — quindi non
  esiste più la cornice nativa Tauri `TAURI_DRAG_RESIZE_BORDERS` (che copriva i primi 4 px
  e li rendeva una zona a resize nativo). Tutto il resize è in `widget.js`: bordo/angoli
  0–10 px (cursore a freccia, lato/angolo acceso, `resize_widget` con `x`/`y` per i lati
  sinistro/superiore) e maniglia in basso a destra; il drag del corpo resta. Verificato su
  `w2` sbloccato: bordo destro a 2 px e 6 px, bordo sinistro, angolo, maniglia e drag.
  Con `locked=true` nulla cambia.

### Verifiche

- 69 test Rust (6 nuovi su `place_submenu` — destra/sinistra/monitor a sinistra/clamp/
  y-clamp — e sull'ordine `seq` di apertura/chiusura) + selftest 13/13; build 2.6.0:
  `HWWidgetRs.exe` 5.303.296 byte, SHA-256 `72d627c1…`.
- Copia del profilo reale (`%TEMP%\hw-260-probe`): dopo clic su `w4` nessun pixel
  arancione sul bordo (colori del pannello) e stile `0x14000000`; menu → hover Layout →
  popup `widget-submenu` 190×151 a `(-1251,464)` (destra del menu), in-finestra 0; hover
  Grafica/Tema/Posizione aggiorna voci e posizione; clic su «Card per elemento» →
  `layout=cards`, menu e popup chiusi; «Blocca posizione e dimensioni» → `locked=false`;
  clic fuori, `Esc`, clic su voce del menu principale dal popup → ok; HUD: clic nel popup
  → azione eseguita e clic attraverso ripristinato (`0x80c00b0`), clic fuori ed `Esc` →
  chiusi e clic attraverso ripristinato; `w2` sbloccato: bordo destro 2 px 420→460, 6 px
  460→490, bordo sinistro +25 con `x` −25, angolo 570×410, maniglia 520×390, drag corpo
  +30; con `locked=true` resize/drag disabilitati.
- **Aggiornamento reale 2.5.2 → 2.6.0 (GitHub)**: la 2.5.2 installata (`8d26cab5…`,
  5.269.504 byte) avviata sul profilo reale passa a `72d627c1…` (5.303.296 byte) in ~12 s
  (nuovo PID 6588, `HWWidgetRs.old.exe` rimosso). Profilo reale intatto: `main` 326×998,
  `w4` 316×456, entrambi `locked=true`, `clickThrough=false`, `panelgraph`, offset
  (17,16)/(361,17); `w2/w3/w5` chiusi; `autoUpdate=true`. Sul profilo reale 2.6.0:
  clic su `w4` → pixel del bordo (12,29,46)/(50,59,78)/(15,28,48)/(60,57,68), nessun
  (247,99,12); tasto destro → menu solo su `w4` (`main` senza menu), hover Layout → popup
  `widget-submenu` 190×151 a `(-1251,464)` con focus, voci Layout e «Pannello con grafici»
  ✓, sottomenu in-finestra 0; pixel del popup non arancioni; `Esc` → menu e popup chiusi,
  configurazione invariata. Screenshot dal profilo reale:
  [`widget-menu-sottomenu.png`](docs/REWRITE/screenshots/widget-menu-sottomenu.png),
  [`widget-senza-bordo.png`](docs/REWRITE/screenshots/widget-senza-bordo.png).
- Dettagli in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.5.2 — 30 dicembre 2026

### Corretto

- **Testo di aiuto del Hub**: l'interruttore «Metriche estese» (Comportamento) ora
  descrive l'allineamento effettivo — «Nella riga del titolo, allineate a destra (dopo
  la ⓘ)…» (EN: «In the title row, right-aligned (after the ⓘ)…») — invece di «Accanto
  alla ⓘ…». Solo testo IT/EN in `hub.js`: nessun cambiamento funzionale rispetto alla
  2.5.1.

### Verifiche

- 63 test Rust + selftest 13/13; aggiornamento reale 2.5.1 → 2.5.2 in ~11 s (exe
  `8d26cab5…`, nuovo PID 50016, profilo reale intatto: `main` 326×998 e `w4` 316×456 in
  clic attraverso). Sul profilo reale 2.5.2: `main` con metriche estese allineate a
  destra (fine testo = bordo destro header = 313 px), `w4` «Saldo disponibile $14,61»
  con contenuto 434/434 px e grafico 110 px, tasto destro su `w4` → menu solo su `w4`
  (`main` senza menu), clic fuori → ripristino; Hub editor con il nuovo testo di aiuto e
  footer `v2.5.2`. Screenshot dal profilo reale:
  `widget-metriche-estese.png`, `widget-deepseek-spazio.png`,
  `widget-hud-menu-un-solo.png`, `hub-editor-metriche-estese.png`. Dettagli in
  [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.5.1 — 30 dicembre 2026

### Corretto

- **Allineamento delle metriche estese**: nella riga del titolo di Pannello/Pannello+grafici
  i valori extra (GHz, watt, °C, RPM, GB, link) sono ora **allineati a destra**: partono
  dal bordo destro della riga (dopo la ⓘ del titolo), non subito dopo la ⓘ come nella
  2.5.0. Solo CSS (`.wv-section-ext { margin-left: auto }`); nessun altro cambiamento
  funzionale rispetto alla 2.5.0.

### Verifiche

- 63 test Rust + selftest 13/13; verifica sul profilo di prova e sul profilo reale
  (aggiornamento 2.5.0 → 2.5.1 in ~11 s, exe `1cd7d057…`, nuovo PID 41532, profilo
  intatto): i valori extra terminano sul bordo destro della riga (`main` 326×998:
  `extRight = headRight = 313 px`, `gap = 0`; prima, nella 2.5.0, il testo iniziava a
  x≈106–122 px subito dopo la ⓘ). Dettagli in
  [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.5.0 — 30 dicembre 2026

### Aggiunto

- **Metriche estese per widget (come il monitor di Argus)**: nuovo interruttore
  «Metriche estese» nell'editor del Hub (Comportamento) per ogni widget — campo
  `showSecondary`, attivo di default. Nei layout **Pannello** e **Pannello + grafici** i
  valori extra compaiono nella riga del titolo, **subito a destra della ⓘ**: CPU
  «4,40 GHz · 50 W»; GPU «53,0 °C · 0,59 GHz · 53 W» (la memoria resta la riga VRAM con
  grafico); RAM «28,8/63,1 GB» (la riga Uso mostra la percentuale); Disco
  «47,0 °C · RPM n/d» (lettura e scrittura restano la coppia di grafici); Rete
  «2,9 Gbps» (upload/download restano la coppia di grafici). Nessuna riga o grafico in
  più sotto. In **Righe**, **Card** e **Tessere** le stesse voci sono nelle
  righe/tessere dell'elemento (CPU % · GHz · W; GPU % · °C · GB · GHz · W; RAM % · GB ·
  velocità; disco lettura · scrittura · °C · RPM; rete ↓ · ↑ · link).
- **Sensori**: potenza CPU in watt dal misuratore di energia di Windows (PDH
  `\Energy Meter(*)\Power`, istanza `RAPL_Package0_PKG` in mW → W, fallback somma dei
  core `RAPL_*_CORE`), la stessa sorgente di `cpuPower` di Argus; temperatura del disco
  di sistema via `IOCTL_STORAGE_QUERY_PROPERTY` `StorageDeviceTemperatureProperty`
  (id 52, `STORAGE_TEMPERATURE_DATA_DESCRIPTOR`) dopo aver risolto il disco fisico del
  volume `C:` con `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS`. Nuovi campi snapshot
  `cpu.powerW`, `disk.temperatureC`, `disk.rpm` (`null` = n/d) e serie storico
  `cpuPower`, `gpuClock`, `diskTemp`.
- Limiti dichiarati: la temperatura CPU non è disponibile senza sensori kernel (Argus
  la legge con il driver firmato PawnIO); gli RPM richiedono SMART/ATA con privilegi
  amministrativi (in Argus solo nel servizio privilegiato e nei dettagli disco) e non
  esistono per gli SSD NVMe: in questa app non elevata `disk.rpm` è `null` e la UI
  mostra «RPM n/d» (con suggerimento al passaggio del mouse). Nessun codice di Argus è
  stato copiato (AGPL-3.0): solo elenco metriche e approccio.

### Corretto

- **Menu contestuale su entrambi i widget**: `win.emit` di Tauri 2 invia l'evento a
  tutti i target, quindi `hud-menu-open` raggiungeva ogni widget e ognuno apriva il
  proprio menu. Ora `hud_menu.rs` usa `app.emit_to(EventTarget::webview_window(...))`
  (anche per `hud-menu-close`), `fit_widget` e `backdrop-applied` sono mirati allo
  stesso modo, e `widget.js` registra i listener di finestra (`hud-menu-open`,
  `hud-menu-close`, `fit-request`, `backdrop-applied`) sul target `WebviewWindow` del
  proprio widget. Tasto destro su un widget → menu solo su quel widget; «Adatta
  altezza» agisce solo sul widget richiesto.
- **Spazio eccessivo in basso nel widget DeepSeek**: l'ultima sezione del pannello non
  aggiunge più il proprio margine inferiore e la scheda del grafico «Consumo» non lascia
  margine quando il suggerimento sotto è nascosto (erano ~33 px di margine + 10 px di
  padding). A 316×456 il contenuto naturale passa da ~437 a ~404 px: i ~30 px liberi
  vanno al grafico «Consumo» (canvas 79,5 → 110,2 px), contenuto 434/434 px, `fit=1`
  (prima 433/434 con `fit=0,991` e una fascia vuota in fondo).

### Verifiche

- 63 test Rust (2 nuovi: parsing RAPL/PDH e descrittore temperatura disco) + selftest 13/13.
- Probe sul profilo reale (main 326×998, w4 316×456, entrambi in clic attraverso):
  tasto destro su w4 → menu solo su w4 (main senza menu, classe `.hud`); tasto destro su
  main → solo su main; «Apri Hub» → azione, chiusura e `WS_EX_TRANSPARENT` ripristinato;
  clic fuori → chiusura; `fit_widget` su main → main 516 px, w4 invariato a 456;
  DeepSeek 316×456 → 434/434, extra 30 px, canvas 110,2 px; 316×700 → 678/678; 500×800
  → 778/778; 280×360 → 335/338 `fit=0,958`; metriche estese in header su main (CPU
  «4,40 GHz · 50 W», GPU «53,0 °C · 0,59 GHz · 53 W», RAM «28,8/63,1 GB», Disco
  «47,0 °C · RPM n/d», Rete «2,9 Gbps»), toggle del Hub che aggiorna il widget dal vivo
  e layout Righe/Card/Tessere verificati con le stesse voci. Dettagli e screenshot in
  [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.4.0 — 30 dicembre 2026

### Aggiunto

- **Menu contestuale in HUD (clic attraverso)**: con «HUD (clic attraverso)» attivo il
  tasto destro su un widget apre comunque il menu. Un hook globale `WH_MOUSE_LL`
  (`hud_menu.rs`) rileva il tasto destro solo sopra un widget in clic attraverso
  **visibile** in quel punto (controllo di z-order: se il widget è coperto da un'altra
  finestra, il clic resta all'altra finestra), sopprime quel tasto destro per la
  finestra sottostante, sospende temporaneamente il clic attraverso del solo widget
  (la configurazione `clickThrough` non cambia), chiede alla WebView di aprire il menu
  e ripristina tutto alla chiusura: voce scelta, clic fuori dal widget, cambio HUD o
  chiusura del widget. Sono attive tutte le voci del menu (Porta in primo piano,
  Adatta altezza, Blocca posizione e dimensioni, Layout, Grafica, Tema, Posizione, HUD,
  Apri Hub, Chiudi widget). Nuovo comando `hud_menu_closed`, eventi `hud-menu-open` e
  `hud-menu-close`.
- **Grafico DeepSeek adattivo**: il grafico giornaliero «Consumo» (`wv-ds-canvas`)
  partecipa allo spazio extra (`--wv-extra`) come i grafici dei sensori; il conteggio
  dei grafici in `syncScale` include ora il grafico DeepSeek. Allungando o allargando
  il widget il grafico cresce e il contenuto riempie la finestra; riducendolo, la scala
  `fit` lo rimpicciolisce.

### Corretto

- **Widget DeepSeek non si adattava alle dimensioni personalizzate**: modificando
  Larghezza/Altezza dal Hub (o ridimensionando) la finestra cambiava ma il contenuto
  restava alla misura precedente (es. 316×700 → contenuto 438 px, ~285 px vuoti in
  basso). Ora 316×700 → contenuto 678/678 px con grafico da 80 a 320 px; 500×800 →
  778/778 px; 280×360 → `fit=0,899`. La visibilità iniziale del grafico è coerente con
  i dati già presenti e `setAi` ricalcola scala/spazio extra quando il grafico compare
  o scompare.
- **Menu in HUD e clic attraverso**: prima, con HUD attivo, il tasto destro non
  produceva nulla (il widget ignorava il mouse e la WebView non riceveva l'evento).

### Verifiche

- 61 test Rust + selftest 13/13.
- Probe con lo stato reale (main 326×998 e w4 316×456, entrambi in clic attraverso):
  tasto destro fisico su w4 e main → menu aperto; clic fisico su «Apri Hub» → azione
  eseguita, menu chiuso, `WS_EX_TRANSPARENT` ripristinato; clic fuori → chiusura e
  ripristino; ciclo HUD on/off dalla voce del menu verificato (config `clickThrough`
  coerente); grafico DeepSeek adattato via IPC e dal Hub editor (316×650 → 628/628,
  extra 190 px). Dettagli e screenshot in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).
- Aggiornamento reale della 2.3.0 installata → 2.4.0 da GitHub: exe sostituito in ~11 s,
  riavvio, profilo reale intatto (main 326×998 e w4 316×456, entrambi in clic attraverso);
  sul profilo reale: tasto destro su w4 e main → menu, «Apri Hub» → azione e ripristino
  del clic attraverso, DeepSeek 316×700 → 678/678 px con grafico 320 px (poi ripristinato
  316×456). Screenshot `widget-hud-menu.png` e `widget-deepseek-adattato.png` dal profilo
  reale.

## 2.3.0 — 30 dicembre 2026

### Aggiunto

- **Import delle chiavi dalla versione classica**: al primo avvio della 2.3.0, se il
  nuovo profilo non ha una chiave DeepSeek `sk-…` valida, l'app legge una sola volta
  `%APPDATA%\HWWidget\keys.dat` (poi `.bak`; DPAPI CurrentUser senza entropia) e importa
  la chiave API classica; il token di utilizzo attuale non viene sostituito, OpenAI e
  Anthropic si copiano solo se vuoti, una chiave nuova valida non viene mai sovrascritta.
  In **Hub → AI & provider** compare «Importa dalla versione classica»
  (`import_legacy_secrets`, `bootstrap.legacyKeysAvailable`). Il file classico non
  viene modificato. **Risolve il Saldo DeepSeek non visibile**: la chiave valida era
  nella versione classica, mentre nel nuovo profilo c'era un UUID scambiato per API key.
- **Indicatore di ridimensionamento**: con il widget sbloccato, sui bordi/angoli il
  cursore diventa la freccia di ridimensionamento (cornice nativa Tauri sui primi 4 px,
  gestione JS fino a 10 px) e il lato/angolo puntato si accende di 3 px con il colore
  accento; la maniglia in basso a destra resta disponibile.

### Corretto

- **Widget non ridimensionabili**: i widget importati dalla classica nascevano con
  `locked=true` e non c'era alcun indizio del blocco. Ora l'import legacy li crea
  **sbloccati** e al primo avvio della 2.3.0 i widget bloccati esistenti vengono
  sbloccati una volta (flag `lockedCleared`); «Blocca posizione e dimensioni» resta nel
  menu contestuale per ribloccare.
- **Misura finale persa durante il resize**: `save_throttled` scartava gli eventi
  `Resized`/`Moved` dentro la finestra di 350 ms (config salvata 331×580 per una finestra
  396×580). Ora, se un evento arriva dentro il throttle, viene pianificato un salvataggio
  differito dell'ultimo stato in memoria; la misura scelta dall'utente è persistita.
- **Contenuto che non riempiva l'altezza allargando**: il calcolo `fit` si fermava al
  primo valore che entrava, lasciando ~36 px vuoti a 396 px di larghezza. Ora cerca la
  scala più grande che entra (come `Rebuild` classico, correggendo sul contenuto
  misurato); lo spazio extra continua ad andare ai grafici (`--wv-extra`).
- **Ridimensionamento dai lati sinistro/superiore**: `resize_widget` applicava `x`/`y`
  solo se forniti entrambi; il drag JS da sinistra/sopra non spostava la finestra e si
  interrompeva uscendo dal bordo. Ora accetta anche un solo asse e il bordo opposto
  resta fermo.

### Verifiche

- 61 test Rust (4 nuovi: merge chiavi classiche, lettura `keys.dat` DPAPI senza entropia
  con fallback `.bak`, `locked` non ereditato, flag di migrazione) + selftest 13/13.
- Profilo reale copiato: migrazione automatica (`legacyKeysImported`, `lockedCleared`),
  widget sbloccati, DeepSeek **Saldo $15,60** (era `n/d`), resize nativo e da bordo JS
  con contenuto che si riadatta e config salvata coerente.
- Aggiornamento reale della 2.2.0 installata → 2.3.0 da GitHub: exe sostituito in ~11 s,
  riavvio, profilo reale migrato (5 widget sbloccati, posizioni/dimensioni originali
  intatte, chiave classica importata, `Saldo disponibile $15,57`, Oggi/Mese reali).
  Dettagli in [06_VERIFICA.md](docs/REWRITE/06_VERIFICA.md).

## 2.2.0 — 30 dicembre 2026

### Aggiunto

- **Aggiornamenti automatici firmati**: controllo all'avvio e ogni 6 ore (preferenza
  `autoUpdate`, attiva di default), download da GitHub Releases, verifica di dimensione,
  SHA-256 e firma ECDSA P-256, sostituzione dell'eseguibile e riavvio. In **Hub →
  Impostazioni → Aggiornamenti**: stato, note della release, «Controlla ora», «Installa
  aggiornamento». `bootstrap.update` + evento `update-status`.
- **Firma della release**: `rust/scripts/sign-release.ps1` genera `update.json` firmato e
  `HWWidgetRs.exe.sha256`; la chiave privata P-256 sta in `%USERPROFILE%\.hwwidget\`
  (mai nel repository), la pubblica è incorporata in `rust/src-tauri/src/update.rs`
  (fingerprint `48b1f8e74872246a3748177bc5c4a0b14603884889617a2398cce5ce44a39c6d`).
- **Pubblicazione e installazione**: `rust/scripts/publish-release.ps1` (release GitHub
  con `HWWidgetRs.exe`, `.sha256`, `update.json`, marcata latest) e
  `rust/scripts/install.ps1` (copia in `%LOCALAPPDATA%\Programs\HWWidgetRs`, collegamento
  nel menu Start, autostart HKCU, avvio).
- **Menu contestuale del widget** allineato alla classica: voce rapida «Blocca posizione e
  dimensioni» e sottomenu «Posizione» con «Sempre in primo piano», «Tieni sul desktop
  (Win+D)», «Reimposta posizione».
- **Ridimensionamento dai bordi/angoli** (7 px, cursore dedicato) oltre alla maniglia,
  come `EdgeAt`/`StartResize` della classica; i bordi sinistro/superiore spostano la
  finestra mantenendo fermo il bordo opposto.

### Corretto

- **Widget importati bloccati** (`Locked=true` dalla classica): prima non c'era modo di
  sbloccarli dal widget (drag e maniglia disattivati, menu senza la voce). Ora si
  sbloccano dal menu contestuale e si trascinano/ridimensionano subito.
- **Tieni sul desktop (Win+D)**: applicato l'owner sul desktop shell (`Progman`/`WorkerW`)
  come `SetDesktopOwner` della classica; i widget restano visibili con Win+D.
  «Reimposta posizione» riporta il widget nella posizione a cascata del monitor primario.
- **Tasto destro**: il menu non ruba più il focus con `focus()` programmatico; le voci
  agiscono sul widget corrente.
- **DeepSeek**: una chiave API non valida in formato (es. un UUID copiato al posto della
  chiave `sk-…`) riceve il messaggio specifico «deve iniziare con sk-…» invece del generico
  «non autorizzata»; il Hub blocca Verifica/Salva con un avviso chiaro e indica dove
  creare la chiave; il widget mostra il motivo sotto «Saldo n/d» quando il token di
  utilizzo funziona ma il saldo no; lo stato provider diventa «Saldo non letto» invece di
  «Errore».
- **Verifica build**: `build.ps1 -Target selftest` esegue il selftest sull'eseguibile di
  release in `dist\` (prima ricadeva sulla build debug).

### Note

- La 2.2.0 va installata una volta (la 2.1.0 non contiene l'updater); dalla 2.2.0 in poi
  gli aggiornamenti automatici funzionano.
- Il binario non è firmato Authenticode (nessun certificato CA disponibile): la build è
  autenticata dalla firma di release P-256 verificata prima di ogni installazione.
- Resta il limite noto: un click sulla WebView2 può far disegnare da Windows il sottile
  bordo accento (arancione su questo PC) lungo il perimetro arrotondato; in HUD non
  compare. `Esc`/tastiera non raggiungono la finestra del widget (`NOACTIVATE`).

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
