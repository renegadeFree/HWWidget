# Sicurezza di HW Widget Next

Questo documento descrive modello di minaccia, modifiche rispetto a HW Widget 1.2.4,
controlli implementati, verifiche e rischi residui. La data di riferimento è il 24
dicembre 2026.

## 1. Modello di minaccia e principi

L'applicazione è un processo utente (`asInvoker`) che mostra dati locali e, su richiesta
dell'utente, legge saldi/costi da API HTTPS. Non richiede privilegi di amministratore,
non apre porte di rete, non installa servizi e non esegue codice remoto arbitrario.

Si considerano:

- **altri utenti locali** e file copiati/backup: non devono leggere segreti o dati di
  fatturazione;
- **contenuti di rete ostili** (MITM, redirect, risposte malevole/giganti, JSON
  malformato, release compromessa): non devono portare a esecuzione di codice o
  divulgazione di credenziali;
- **input locale non fidato** (config manuale, file legacy, argomenti CLI): non deve
  causare path traversal, crash o valori fuori scala;
- **software in esecuzione nello stesso account**: è considerato in parte affidabile per
  il modello Windows (può leggere la memoria del processo, usare DPAPI come l'utente,
  modificare i suoi file). Non si promette isolamento da malware same-user; si riduce la
  superficie e si evitano copie inutili di segreti.

Principi: minimizzazione dei segreti, secure-by-default, fail-closed sulle decisioni di
sicurezza, nessuna fiducia implicita nella rete o in file esterni, nessuna dipendenza
di terze parti, privilegi minimi, log senza segreti.

## 2. Cosa è cambiato rispetto alla versione classica

| Rischio rilevato nell'audit della v1.2.4 | Gravità | Stato nel fork |
|---|---|---|
| Aggiornamento automatico senza firma, hash facoltativo, URL/redirect non vincolati, esecuzione da `%TEMP%`, `--update-silent` | Alta | **Eliminato**: canale spento se non configurato in build; manifest firmato ECDSA P-256 con chiave pubblica incorporata; SHA-256 e dimensione obbligatori; allowlist host; nessun redirect automatico; file esclusivo sotto `%LOCALAPPDATA%`; niente modalità silenziosa |
| WebView2 persistente + hook JS che intercetta `Authorization` e `localStorage.userToken` su `*.deepseek.com`, senza controllo origine | Alta | **Eliminato**: rimossi WebView2, profilo browser, hook JS e acquisizione automatica. Il token di sessione DeepSeek (opzionale) si inserisce solo a mano, viene verificato fail-closed e cifrato; nessun dato di navigazione è conservato |
| Segreti in un blob DPAPI senza entropia, con `.bak`, copia in `backup\` e residui dopo la disinstallazione | Media | **Corretto**: DPAPI CurrentUser + entropia applicativa + `CRYPTPROTECT_UI_FORBIDDEN`; file unico `secrets.dat` in `%LOCALAPPDATA%`, nessun backup; errori di scrittura propagati; `Clear()` e disinstallazione eliminano i segreti; PasswordBox mai precompilate |
| Redirect HTTP automatici con header `x-api-key`; URL updater non vincolati | Media | **Corretto**: `AllowAutoRedirect=false`; endpoint fissi HTTPS; header auth solo sull'host previsto; risposte limitate; update con redirect manuali verso allowlist |
| .NET 8 fuori supporto, WebView2 e System.Management/WMI, `nvml.dll` risolto per nome | Media | **Corretto**: .NET 10 LTS, zero pacchetti NuGet; niente WMI; NVML caricato solo da percorsi assoluti di sistema |
| Verifica token DeepSeek fail-open | Bassa | **Corretto**: contratto stretto su entrambe le risposte; nessun salvataggio o successo senza dati validi |
| Installer non atomico, termina processi per nome, flag distruttivi silenziosi, nessun `asInvoker` | Bassa | **Corretto**: `asInvoker`, staging + replace atomico + rollback, hash payload verificato, termina solo processi con path installato, conferma per la disinstallazione |
| Dump JSON grezzi e log in `%TEMP%`, flag di test in release | Bassa | **Corretto**: nessun dump; `--selftest` offline in directory casuale rimossa; nessuna scrittura in `%TEMP%` con nome fisso |
| Mutex/evento prevedibili, autostart "auto-riparato" verso qualunque copia | Bassa | **Corretto**: nomi derivati da SID utente + data dir; nessun dato sensibile via evento; rimossa la correzione automatica del registro |

## 3. Controlli implementati

### 3.1 Segreti

- `SecretStore` salva un unico blob in `%LOCALAPPDATA%\HWWidgetNext\secrets.dat`; non
  esistono `.bak`, cartelle `backup`, copie in chiaro o copie dei segreti nell'installer.
- DPAPI `CurrentUser` con entropia derivata da SID utente + dominio applicativo;
  `CRYPTPROTECT_UI_FORBIDDEN`; output liberato con `LocalFree`, buffer nativi e
  plaintext azzerati prima di essere rilasciati.
- Scrittura atomica con file temporaneo casuale, `WriteThrough` e `Flush(true)`; gli
  errori di salvataggio vengono propagati.
- `Clear()` sovrascrive il file con byte casuali e lo elimina. L'uninstaller fa lo stesso
  su `secrets.dat` e rimuove i download in `updates`.
- Le `PasswordBox` dell'Hub partono sempre vuote: i segreti salvati non vengono mai
  ricaricati nella UI. Un campo vuoto significa "mantieni"; "Cancella chiavi salvate"
  elimina tutto.
- Input segreti: rimozione di CR/LF e caratteri di controllo, lunghezza massima 8192;
  token tra virgolette o oggetto `{"value":"…"}` normalizzato. Un token DeepSeek uguale
  all'API key viene rifiutato.
- **Limite dichiarato**: DPAPI CurrentUser protegge da altri utenti, accesso offline e
  copie del profilo, non da malware che gira nello stesso account. Non esiste una
  protezione software efficace contro tale malware.

### 3.2 Rete e AI

- `NetworkPolicy`: solo HTTPS assoluto, niente userinfo/porta/frammento; host espliciti;
  `AllowAutoRedirect=false`; `UseCookies=false`; timeout; limite di risposta 4 MB;
  nessuna compressione automatica; TLS predefinito di .NET senza callback di bypass.
- Endpoint fissi: `api.deepseek.com`, `platform.deepseek.com`, `api.openai.com`,
  `api.anthropic.com`; ogni chiamata verifica host/schema con `EnsureEndpoint`.
- Nessun redirect seguito per le chiamate AI: un 3xx è un errore; gli header di
  autenticazione non possono quindi seguire un salto verso un altro host.
- Errori e `Status` non contengono token, chiavi, header o corpi di risposta. I corpi
  non vengono scritti su disco.
- DeepSeek: saldo dall'API ufficiale con API key; token/richieste/cache/costi dalle API
  interne della dashboard con token di sessione **inserito manualmente**. Questi due
  endpoint non sono API pubbliche documentate: il token è una credenziale di sessione
  dell'account, va trattato come una password, può scadere ed è cancellabile.
- Verifica token fail-closed: entrambe le risposte devono essere 2xx, JSON valido,
  `code` numerico presente e uguale a 0, `data.biz_data` presente e con dati attesi non
  vuoti. Solo dopo esito positivo l'Hub salva. Un 401/403 produce un messaggio di token
  non valido/scaduto, senza echo del valore.
- OpenAI/Anthropic: spesa del mese di calendario UTC e ultimi 7 giorni; paginazione
  limitata e segnalata se troncata. Le chiavi amministrative/billing sono facoltative.
- Log CLI Codex/Claude: scansione locale limitata a file `.jsonl`, numero massimo di
  file, 2 MB per file, skip dei reparse point, cache per dimensione/mtime e potatura;
  vengono estratti solo numeri aggregati, nessun contenuto dei log.
- Nessun dato viene inviato a terzi; non c'è telemetria. Le uniche connessioni sono
  quelle richieste dall'utente (refresh AI/manuale, controllo aggiornamenti se
  configurato).

### 3.3 Aggiornamenti firmati

- La build incorpora `UpdateFeedUrl` e `UpdatePublicKeyPem` solo se passati in build
  (`-p:UpdateFeedUrl=… -p:UpdatePublicKeyPem=…`). **Nella build consegnata il canale è
  spento**: l'Hub lo dichiara e non effettua richieste all'avvio.
- Manifest schema 1: versione, tag, `assetName` esattamente `HWWidgetNextSetup.exe`,
  URL HTTPS, SHA-256, dimensione, data UTC, note opzionali, firma ECDSA P-256 SHA-256
  (IEEE P1363, base64) su una forma canonica deterministica.
- Il verifier controlla schema, tipi, versione strettamente maggiore (anti-downgrade),
  coerenza tag/versione, nome asset, URL/allowlist, hash, dimensione, data e firma;
  qualunque anomalia rifiuta il manifest.
- Allowlist: l'host del feed; se il feed è GitHub, anche `github.com`,
  `objects.githubusercontent.com`, `release-assets.githubusercontent.com`. Sono
  rifiutati IP letterali, localhost, porte esplicite, userinfo, frammenti.
- Download in directory casuale `run-<guid>` sotto `%LOCALAPPDATA%\HWWidgetNext\updates`,
  file esclusivo (`CreateNew`, `FileShare.None`, `WriteThrough`), limite esatto alla
  dimensione firmata, SHA-256 incrementale, controllo `Content-Length` se presente,
  cleanup completo su errore/cancellazione, progressi limitati a ~10 aggiornamenti/s.
- Avvio installer diretto (`UseShellExecute=false`, `ArgumentList`), solo per il file
  atteso dentro la directory aggiornamenti; nessun `--update-silent`, nessun download
  automatico senza conferma esplicita.
- Lo strumento `tools/HWWidgetNext.Release` genera chiavi P-256, firma e verifica
  manifest; la chiave privata non entra mai nel repository.
- **Limite residuo**: la fiducia si basa sulla chiave privata di firma. Se la chiave
  privata viene compromessa, un attaccante può firmare un aggiornamento malevolo.
  Conservarla offline/protetta e ruotarla è responsabilità del manutentore. Il canale
  resta sicuro rispetto a compromissione di rete/release hosting finché la chiave è
  segreta.

### 3.4 Installer

- Manifest `asInvoker` + `PerMonitorV2`; installazione per-utente in
  `%LOCALAPPDATA%\Programs\HWWidgetNext`; nessuna elevazione, nessun servizio.
- L'installer incorpora applicazione e hash SHA-256; prima di scrivere ricalcola
  l'hash del payload e rifiuta se non corrisponde. Scrive in file temporaneo casuale
  nella directory target con `WriteThrough`, poi `File.Replace` atomico con backup di
  rollback; in caso di errore ripristina. La copia dell'installer per la disinstallazione
  è scritta atomicamente.
- Scorciatoie create con `IShellLinkW`/`IPersistFile` (niente WScript/COM scripting).
- Aggiornamento: attende solo il PID passato se il suo path è l'eseguibile installato e
  gli eventuali processi con lo stesso path; non termina processi omonimi di altri
  percorsi.
- Disinstallazione: conferma sempre richiesta; rimuove solo collegamenti/registro propri
  e file sotto la directory target; elimina `secrets.dat` con sovrascrittura; lascia le
  impostazioni widget come dichiarato; segnala eventuali rimozioni differite.
- `--verify` verifica l'integrità del payload senza installare nulla.

### 3.5 Dati locali, configurazione, IPC

- Dati in `%LOCALAPPDATA%\HWWidgetNext` (non Roaming): `widgets\`, `secrets.dat`,
  `preferences.json`, `language.txt`, `updates\`, `reports\`. Nessuna condivisione con
  `%APPDATA%\HWWidget` della versione classica.
- ID widget in allowlist `[A-Za-z0-9][A-Za-z0-9_-]{0,31}`; ogni percorso viene risolto e
  verificato come contenuto in `widgets\`; dimensione config massima 256 KB.
- `WidgetConfig.Sanitized()` valida tipi, valori finiti, range, enum, colori
  `#RRGGBB`/`auto`, chiavi e provider; niente stringhe nulle/caratteri di controllo.
  Scrittura atomica con backup solo per le impostazioni (non per i segreti).
- Import legacy (`--import-legacy`): legge **solo** `settings*.json` dalla vecchia
  cartella; non apre `keys.dat`, `.bak` o `webview`; rifiuta overwrite senza `--force`.
- Istanza singola: mutex/evento `Local\HWWidgetNext.<hash(SID+dataDir)>.…`; l'evento
  può solo chiedere di mostrare l'Hub, nessun dato o comando sensibile. Un processo
  same-user può comunque creare il mutex prima dell'app (DoS di avvio) o aprire l'Hub:
  rischio basso accettato e documentato.
- Autostart: sola chiave HKCU `Run\HWWidgetNext`, scritta solo su azione dell'utente;
  nessuna modifica silenziosa all'avvio.
- Menu/lingua: nessuna esecuzione di comandi; l'unica apertura browser è un URL fisso
  `https://platform.deepseek.com/` con `UseShellExecute=true` da pulsante esplicito.

### 3.6 Runtime, dipendenze, native

- .NET 10 LTS (`net10.0-windows`, SDK 10.0.405); nessun pacchetto NuGet di terze parti.
- Rimossi WebView2, System.Management/WMI, System.CodeDom e la diagnostica che salvava
  risposte grezze in `%TEMP%`.
- NVML: `NativeLibrary.TryLoad` solo su percorsi assoluti
  `%SystemRoot%\System32\nvml.dll` e `%ProgramFiles%\NVIDIA Corporation\NVSMI\nvml.dll`,
  export risolti con `GetExport`; nessun `DllImport("nvml.dll")` che possa risolvere da
  directory dell'utente. Senza NVML la GPU mostra `n/d`.
- PDH/`GetIfTable2`/`CallNtPowerInformation`/SMBIOS: chiamate read-only, controlli su
  handle e dimensioni buffer, `try/finally` per liberare query e memoria.
- Manifest `asInvoker`, `longPathAware`, DPI PerMonitorV2.
- Diagnostica: `--selftest` è offline (niente rete, registro o chiavi reali), usa una
  directory temporanea casuale e la elimina; `--version`/`--help` non toccano dati.
  Errori imprevisti: log locale `reports\error.log` (max 256 KB), senza segreti.

## 4. Verifiche di sicurezza automatiche

Sono eseguite da `build.ps1 -Target test` (dettagli e risultati in
[VERIFICA.md](VERIFICA.md)):

- validazione config/ID/path traversal, fallback backup, size limit;
- DPAPI round-trip, assenza di plaintext/.bak, manomissione rifiutata, rotazione, clear;
- normalizzazione segreti e rifiuto CRLF/oversize;
- `NetworkPolicy`: HTTP/host/porta/userinfo/suffisso rifiutati, redirect non seguito,
  limite risposta e `Content-Length`;
- AI: fail-closed token, token == API key, header auth, redirect, schema, paginazione,
  valute, log scanner con fixture;
- update: manifest valido, manomissione di ogni campo, chiave errata, downgrade, host
  non consentito, redirect, hash/dimensione, file rimosso su errore, canale non
  configurato;
- self-test offline incorporato nell'app.

## 5. Rischi residui e limiti dichiarati

1. **Same-user malware**: DPAPI, ACL del profilo e file locali non isolano da codice
   malevolo nello stesso account; può inoltre simulare input o sostituire l'eseguibile
   nella cartella utente. Mitigazione: nessuna elevazione, superficie minima, nessun
   servizio, nessun backup di segreti, aggiornamenti firmati.
2. **Token di sessione DeepSeek manuale**: è una credenziale ampia dell'account. Il fork
   non la raccoglie più automaticamente, ma se incollata resta valida finché non scade o
   non si effettua logout. Usare l'API key ufficiale quando basta il solo saldo;
   cancellare il token dall'Hub quando non serve.
3. **API interne non ufficiali**: `platform.deepseek.com/api/v0/...` possono cambiare o
   essere soggette a termini d'uso. Il fork fallisce chiuso e mostra `n/d`; non invia
   dati a terzi. Per un uso strettamente conforme, usare solo l'endpoint ufficiale di
   saldo e lasciare vuoto il token di sessione.
4. **Aggiornamenti disattivati di default**: per abilitarli serve pubblicare un fork con
   feed HTTPS e chiave pubblica incorporata; la chiave privata va custodita con cura.
   Senza canale, l'Hub mostra lo stato e non contatta la rete.
5. **Chiavi API di fatturazione**: OpenAI/Anthropic admin key hanno privilegi elevati;
   sono opzionali. Se usate, ruotarle e cancellarle quando non servono. DPAPI non le
   protegge da malware same-user.
6. **Firme Authenticode**: gli artefatti di questo fork non sono firmati con un
   certificato di code signing commerciale. Gli aggiornamenti sono autenticati dal
   manifest firmato con chiave P-256; per distribuzione pubblica si raccomanda anche la
   firma Authenticode dell'installer.
7. **Chiave di sessione/account e cache DNS/TLS**: si usa la validazione TLS di sistema,
   senza certificate pinning; un'eventuale CA compromessa o proxy configurato dall'utente
   può vedere il traffico. Non sono implementati bypass di certificati.
8. **Terminazione del processo**: l'app non installa driver né meccanismi di
   autodifesa; un processo same-user con privilegi sufficienti può terminarla.

## 6. Segnalazioni

Per un fork locale non esiste un canale di sicurezza pubblicato. Prima di pubblicare:
abilitare GitHub Security Advisories/private vulnerability reporting, indicare un
contatto e una policy di divulgazione responsabile; non inserire segreti reali in issue,
log o screenshot.
