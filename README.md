# HW Widget Next

Widget di monitoraggio per Windows 11 con materiale acrilico/Mica, grafici in tempo
reale, un hub di controllo in stile Impostazioni di Windows e moduli AI/DeepSeek.

Questo è un **fork-riscrittura** di HW Widget 1.2.4: stessa idea, stessi cinque layout,
stessa estetica (palette, tipografia, grafici, hub, menu, tray), ma codice nuovo,
architettura modulare, prestazioni migliori e sicurezza impostata su basi diverse.

- **Ramo fork**: `fork/hwwidget-next` (la versione classica resta su `main`, tag `v1.2.4`).
- **Prodotto**: HW Widget Next 2.0.0 · `HWWidgetNext.exe` · .NET 10 LTS.
- **Isolamento**: dati in `%LOCALAPPDATA%\HWWidgetNext`, installazione in
  `%LOCALAPPDATA%\Programs\HWWidgetNext`. La vecchia HWWidget non viene toccata.
- **Nessuna dipendenza NuGet di terze parti**: solo WPF/BCL e P/Invoke mirati.

### Anteprime del fork

| Hub di controllo | Widget live | DeepSeek |
|---|---|---|
| ![Hub](docs/screenshots/hub-widget.png) | ![Widget principale](docs/screenshots/live-widget-main.png) | ![DeepSeek](docs/screenshots/live-widget-ds.png) |

Altre immagini in [docs/screenshots](docs/screenshots) e i riferimenti della versione
desktop in [docs/reference](docs/reference).

> [!IMPORTANT]
> **Cambio di sicurezza deliberato**: sono stati rimossi WebView2 e la raccolta automatica
> del token di sessione DeepSeek. Il token di utilizzo, se serve, si incolla a mano
> nell'Hub, viene verificato fail-closed e cifrato con DPAPI. Gli aggiornamenti automatici
> sono **spenti** in questa build finché non viene configurato un canale firmato. Dettagli
> in [docs/SICUREZZA.md](docs/SICUREZZA.md).

## Funzionalità

| Area | Cosa fa |
|---|---|
| Rete | upload/download dell'adattatore attivo, link, grafici; dettagli interfacce |
| CPU | utilizzo, frequenza, nome; dettagli per core (PDH) |
| GPU | utilizzo, VRAM, temperatura, watt, clock da NVML (senza driver NVIDIA: `n/d`); engine GPU su richiesta |
| RAM | utilizzo e velocità configurata (SMBIOS), senza WMI |
| Disco | lettura/scrittura (PDH), capacità volumi su richiesta |
| Grafici | Area, Linea, Barre, Scalini reali; 30 s → 10 min; 0,5/1/2 s; auto-scala corretta anche per Rete/Disco; gradiente e dissolvenza laterale |
| Layout | Righe compatte, Card per elemento, Tessere, Pannello (barre), Pannello + grafici |
| Hub | stile Impostazioni di Windows: aggiungi widget, pagina completa per widget, impostazioni app, lingua (14 lingue), tema, materiale, dimensioni, colori, ordine, comportamento |
| Dettagli | popup live per CPU (core), GPU (engine), RAM, dischi, rete |
| AI | budget rimasto/consumato e token totali per DeepSeek, ChatGPT, Claude; log CLI locali Codex/Claude; chiavi opzionali |
| DeepSeek | saldo ufficiale, disponibilità, costo oggi/mese, modelli con token/cache/costo, grafico ultimi 7 giorni, refresh |
| Shell | tray, doppio clic Hub, menu contestuale completo, hotkey HUD `Ctrl+Alt+H` (fallback `Ctrl+Shift+H`), avvio con Windows, multi-monitor, Win+D, click-through, rendering CPU opzionale |
| Sicurezza | DPAPI + entropia, niente backup segreti, HTTP senza redirect, risposte limitate, aggiornamenti firmati ECDSA P-256, installer atomico `asInvoker` |

## Sicurezza in pratica

- **Chiavi e token** stanno solo in `%LOCALAPPDATA%\HWWidgetNext\secrets.dat`
  (DPAPI CurrentUser + entropia); nessun `.bak`, nessuna copia in `backup\`.
  Le PasswordBox non vengono mai precompilate. Si può cancellare tutto dall'Hub.
- **DeepSeek**: il saldo usa l'API key ufficiale. Token/richieste/cache/costi vengono
  dalle API interne della dashboard e richiedono il **token di sessione del sito**,
  inserito manualmente. È una credenziale di account: usalo solo se necessario e
  cancellalo quando non serve. Nessuna WebView, nessun cookie, nessun hook JS.
- **Aggiornamenti**: il canale è spento se la build non incorpora feed HTTPS + chiave
  pubblica ECDSA P-256. Quando configurato: manifest firmato, SHA-256/dimensione
  obbligatori, allowlist host, niente redirect automatici, file esclusivo sotto
  `%LOCALAPPDATA%`, conferma utente, nessuna modalità silenziosa.
- **Rete**: solo HTTPS verso host fissi; `AllowAutoRedirect=false`; risposte max 4 MB;
  nessun header di autenticazione su host diversi; nessun dump di risposte in `%TEMP%`.
- **Dati**: `--selftest` è offline; nessuna telemetria; l'import legacy copia solo i
  JSON dei widget, mai chiavi o profili browser.
- **Limite dichiarato**: DPAPI e ACL non isolano da malware che gira nello stesso
  account. Vedi [docs/SICUREZZA.md](docs/SICUREZZA.md).

## Struttura del fork

```text
HWWidget.Next.sln
src/
  HWWidget.Core/            modelli, infrastruttura, sicurezza, sensori, AI, UI
  HWWidgetNext/             eseguibile, manifest, icona, CLI
  HWWidgetNext.Setup/       installer per-utente con payload verificato
tests/HWWidgetNext.Tests/   runner console offline (Core, AI, sensori, widget, hub, update)
tools/HWWidgetNext.Release/ chiavi P-256, firma e verifica manifest
docs/                       piano, architettura, sicurezza, verifica, riferimenti grafici
build.ps1                   build / test / publish / installer
```

Dettagli in [docs/ARCHITETTURA.md](docs/ARCHITETTURA.md); piano e audit in
[docs/PIANO.md](docs/PIANO.md); risultati delle prove in [docs/VERIFICA.md](docs/VERIFICA.md).

## Requisiti e build

Serve Windows 10/11 x64 e **.NET SDK 10** (LTS). In questo ambiente il fork usa
`C:\Users\Paolo\.dotnet10` (SDK 10.0.405), installato con lo script ufficiale
`dotnet-install.ps1`. `build.ps1` lo rileva automaticamente.

```powershell
# Build Release della soluzione
.\build.ps1 -Target build

# Test offline (nessuna rete, registro o chiave reale)
.\build.ps1 -Target test

# Publish self-contained + installer, artefatti in artifacts\
.\build.ps1 -Target all

# Solo publish app o solo installer
.\build.ps1 -Target publish
.\build.ps1 -Target installer
```

Comandi equivalenti con il SDK locale:

```powershell
$env:DOTNET_ROOT = "$env:USERPROFILE\.dotnet10"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
dotnet build HWWidget.Next.sln -c Release
dotnet run --project tests\HWWidgetNext.Tests -c Release --no-build
```

Artefatti prodotti da `-Target all`:

- `artifacts\HWWidgetNext.exe` — applicazione self-contained single-file;
- `artifacts\HWWidgetNextSetup.exe` — installer per-utente con payload incorporato e hash;
- `dist-next\HWWidgetNext.exe.sha256` — hash del payload per verifiche di release.

## Uso

```text
HWWidgetNext.exe [--hub] [--data-dir <cartella>]
HWWidgetNext.exe --import-legacy [--legacy-dir <cartella>] [--force]
HWWidgetNext.exe --selftest
HWWidgetNext.exe --version
```

- Avvio normale: icona nel tray e widget configurati. Clic sinistro sul tray:
  mostra/nascondi; doppio clic: Hub; tasto destro: menu.
- `--hub` apre l'Hub (anche nell'istanza già attiva).
- `--import-legacy` importa i soli widget dalla vecchia installazione
  (`%APPDATA%\HWWidget`): posizione, layout, colori, scala, grafici. Non copia
  `keys.dat`, `.bak` o `webview`; richiede `--force` per sovrascrivere widget esistenti.
- `--data-dir` isola dati e istanza (usato dai test; utile per profili separati).
- `--selftest` esegue controlli offline (config, DPAPI, lingua, preset, formattazioni)
  in una directory temporanea casuale rimossa al termine.
- HUD/clic attraverso: attivabile dal menu o dall'Hub; per uscire `Ctrl+Alt+H`
  (oppure menu del tray). In HUD il widget non riceve clic, il tray resta accessibile.
- Tema chiaro/scuro/sistema, materiale (Acrylic sfocato, Mica, Mica Alt, Acrylic DWM,
  pannello pieno), opacità, trasparenza e scala sono nell'Hub o nel menu contestuale.

### Configurazione AI e DeepSeek

In **Hub → Impostazioni app**:

- **DeepSeek API key** (ufficiale, solo endpoint `/user/balance`): per il saldo.
- **Token di utilizzo DeepSeek** (opzionale, API interne dashboard): per token, cache,
  spesa di oggi/mese e grafico. Prendilo dal browser con login su
  `https://platform.deepseek.com/` → F12 → Console →
  `JSON.parse(localStorage.userToken).value`, poi incollalo nell'Hub e premi
  **Verifica e salva token DeepSeek**. Il token scade: se i dati tornano `n/d`, ripeti.
  È una credenziale di sessione: non condividerla e cancellala quando non serve.
- **OpenAI admin key** / **Anthropic admin key** (opzionali): spese del mese corrente
  (UTC) e ultimi 7 giorni tramite API di fatturazione; servono permessi admin/billing.
- **Token Codex/Claude**: letti in locale dai log delle rispettive CLI, senza chiavi.
  I limiti di reset degli abbonamenti non sono esposti da API pubbliche.
- I budget mensili (USD) si impostano nella pagina del widget; il refresh AI è
  configurabile (5/15/60/180 min) o manuale dal pulsante del widget/Hub.

### Aggiornamenti firmati (opzionale)

La build consegnata non include feed né chiave: gli aggiornamenti automatici sono
disattivati e l'Hub lo dichiara. Per un fork pubblicato:

1. genera una coppia P-256 con `HWWidgetNext.Release keygen --private <file> --public <file>`;
2. custodisci la chiave privata fuori dal repository (idealmente offline);
3. pubblica `update.json` firmato e l'installer `HWWidgetNextSetup.exe` su HTTPS;
4. compila con:

```powershell
dotnet build HWWidget.Next.sln -c Release `
  -p:UpdateFeedUrl="https://github.com/<owner>/<repo>/releases/latest/download/update.json" `
  -p:UpdatePublicKeyPem="-----BEGIN PUBLIC KEY-----...
-----END PUBLIC KEY-----"
```

Il formato del manifest, la canonicalizzazione e i comandi di `HWWidgetNext.Release`
sono in [tools/HWWidgetNext.Release/README.md](tools/HWWidgetNext.Release/README.md) e in
[docs/SICUREZZA.md](docs/SICUREZZA.md). Senza entrambi i parametri il canale resta spento.

## Installazione

`HWWidgetNextSetup.exe` è un installer WPF per-utente (`asInvoker`, nessun admin):

- verifica SHA-256 del payload incorporato prima di scrivere;
- installa in `%LOCALAPPDATA%\Programs\HWWidgetNext` in modo atomico con rollback;
- crea collegamenti (Start menu, desktop opzionale) con `IShellLinkW`;
- imposta l'avvio con Windows solo se selezionato (HKCU `Run\HWWidgetNext`);
- registra la voce di disinstallazione in `Apps & features`;
- `--verify` controlla il payload senza installare; `--uninstall` chiede conferma;
  `--update --wait-pid <pid>` è il percorso usato dall'aggiornamento firmato.

La disinstallazione rimuove applicazione, collegamenti, avvio automatico e **segreti**
(`secrets.dat`), lasciando le impostazioni widget in `%LOCALAPPDATA%\HWWidgetNext`.

## Note su differenze e limiti

- **Rimozione dell'acquisizione automatica del token DeepSeek**: scelta di sicurezza;
  resta il flusso manuale con verifica. Non viene più creato alcun profilo WebView2.
- **Aggiornamenti spenti senza feed+chiave**: scelta di sicurezza; il codice firmato è
  presente e testato, va solo configurato in build.
- **WMI rimosso**: clock CPU da API nativa, velocità RAM da SMBIOS; su macchine che non
  espongono SMBIOS la velocità può risultare `n/d` (fallback previsto).
- **GPU**: solo NVML (driver NVIDIA). Su AMD/Intel la sezione GPU mostra `n/d` senza
  impedire l'avvio, come nella versione classica.
- **Dati separati**: il fork non legge automaticamente le impostazioni della vecchia
  HWWidget; usa `--import-legacy` (solo widget). Le credenziali vanno reinserite.
- **Localizzazione**: le ~140 voci storiche mantengono le 14 lingue; le nuove voci
  dell'Hub/sicurezza ricadono sull'italiano (o sull'inglese storico), senza traduzioni
  automatiche inventate. Vedi limiti in [docs/VERIFICA.md](docs/VERIFICA.md).
- **Firma Authenticode**: gli artefatti del fork non hanno un certificato commerciale;
  gli aggiornamenti sono autenticati dal manifest P-256. Per distribuzione pubblica si
  raccomanda anche la firma del setup.

## Documentazione

- [docs/PIANO.md](docs/PIANO.md) — analisi, audit, piano completo, criteri di accettazione.
- [docs/ARCHITETTURA.md](docs/ARCHITETTURA.md) — moduli, flussi, scelte tecniche.
- [docs/SICUREZZA.md](docs/SICUREZZA.md) — modello di minaccia, controlli, rischi residui.
- [SECURITY.md](SECURITY.md) — sintesi e segnalazioni.
- [docs/VERIFICA.md](docs/VERIFICA.md) — test, misure, screenshot e confronto visivo.
- [CHANGELOG.md](CHANGELOG.md) — modifiche del fork.
