> **Questa è la versione classica .NET/WPF (v1.2.4), conservata come storico.**
> La versione corrente è **HW Widget Rs 2.8.0** (Rust + Tauri 2): [scarica l'ultima release](https://github.com/renegadeFree/HWWidget/releases/latest) · [codice e documentazione](https://github.com/renegadeFree/HWWidget/tree/fork/hwwidget-next) · [vetrina del repository](https://github.com/renegadeFree/HWWidget).
>
> Il resto di questo README descrive la versione classica.
# HW Widget

Widget di monitoraggio per Windows 11 con materiale **acrilico/Mica**, grafici in tempo reale
e un hub di controllo in stile Impostazioni di Windows.

![Pannello](docs/hub.png)

![Pannello completo](docs/panel-graphs.png)

## Cosa mostra

| Elemento | Dati | Sorgente (nessun admin; per la GPU serve il driver NVIDIA) |
|---|---|---|
| Rete | upload / download + grafici | `GetIfTable2` (IPv4+IPv6, sceglie l'adattatore attivo) |
| CPU | utilizzo % e frequenza | `GetSystemTimes` + WMI per il clock |
| GPU | utilizzo, VRAM, watt, temperatura | NVML (`nvml.dll` del driver NVIDIA; senza driver la sezione mostra `n/d` e il widget parte lo stesso) |
| RAM | utilizzo, frequenza | `GlobalMemoryStatusEx` + SMBIOS |
| Disco | lettura / scrittura | PDH con contatori in inglese |

## Caratteristiche

- **Layout**: righe compatte, card per elemento, tessere, pannello a barre e pannello con grafici.
- **Grafici**: stile area/linea/barre/scalini, durata 30 s → 10 min, aggiornamento 0,5/1/2 s.
  Arrivano ai bordi del box (a destra, a sinistra e in basso dove serve) e si spengono con
  una leggera sfumatura; il pieno sotto la linea sfuma verso il basso.
- **Dettagli a comparsa**: l'icona accanto a CPU, GPU, RAM, Disco e Rete apre i valori per
  core, gli engine della GPU, le capacità dei volumi e i dati dell'adattatore attivo.
- **Materiale**: acrylic sfocato (sempre sfocato), Mica, Mica Alt, Acrylic DWM o pannello pieno.
- **Multi monitor**: posizione ricordata per monitor (device id + offset in pixel fisici).
- **Desktop**: *Tieni sul desktop* evita che Win+D nasconda il widget.
- **Adattamento**: il contenuto si scala per entrare nella finestra e lo spazio libero lo
  prendono i grafici; cresce solo quando una modifica dall'hub lo rende più alto.
- **Lingue**: interfaccia in 14 lingue (italiano, inglese, russo, cinese, coreano, giapponese,
  hindi, tedesco, spagnolo, francese, greco, portoghese, arabo).
- **Hub di controllo**: una pagina per widget con tutte le opzioni, applicate in tempo reale,
  più inserimento manuale di numeri e colori e riordino delle sezioni.
  **Widget chiusi**: la configurazione resta salvata e si riapre da *Impostazioni app → Widget chiusi*.
- **Tray**: doppio clic = hub, clic singolo = mostra/nascondi, tasto destro = menu.
- **Avvio con Windows**, icona dell'app e installer standalone.
- **Sezione AI** (solo numeri, senza grafici): budget rimasto, budget consumato e token
  totali per ogni fornitore attivo. Saldo DeepSeek dall'API, spesa OpenAI/Anthropic dalle
  API di fatturazione (chiavi salvate con DPAPI), token di ChatGPT/Claude dai log locali
  delle CLI, budget rimasto = budget mensile − speso (budget per widget, nell'hub).
  Spegnendo un fornitore le sue righe spariscono dal widget.

  ![Widget AI](docs/ai.png)

- **Widget DeepSeek** dedicato (preset "Solo DeepSeek"), con gli stessi dati del monitor di
  riferimento [Joyi-code/DeepSeekMonitorWindows](https://github.com/Joyi-code/DeepSeekMonitorWindows):
  saldo e disponibilità, costo di oggi e del mese, una riga compatta per modello (badge, token,
  barra della quota, cache hit, costo) e il grafico degli ultimi 7 giorni con valori e date.
  In alto a destra un unico pulsante di aggiornamento: rilegge subito saldo, token e API.
  Saldo dall'API ufficiale; uso, spesa e cache hit dalle API interne di
  `platform.deepseek.com` (l'API ufficiale non li espone), con il token di sessione del sito.
  Per prenderlo: *Hub → Impostazioni app → Chiavi → "Accedi e prendi il token (automatico)"*
  apre platform.deepseek.com dentro l'app e lo salva da solo (come il monitor di riferimento:
  WebView2 + script che legge `localStorage.userToken` e l'header `Authorization` delle
  chiamate). Il pulsante *Metodo manuale* spiega in alternativa il copia-incolla da
  F12 → Console. Il token scade: se i dati tornano `n/d`, ripeti (il login resta salvato).

  Diagnostica: `HWWidget.exe --dstest` (saldo e uso, con le risposte grezze salvate in %TEMP%)
  e `--dslogin-test` (catena di acquisizione del token).

  ![Widget DeepSeek](docs/deepseek.png)

- **Aggiornamento automatico** dalle release GitHub: controlla, chiede, scarica e riavvia.
  Se la release pubblica anche `HWWidgetSetup-….exe.sha256` oppure `SHA256SUMS.txt`, l'installer
  scaricato viene verificato prima di essere eseguito (senza hash la verifica è saltata).
  `HWWidget.exe --update-silent` fa lo stesso giro senza interfaccia (per aggiornamenti
  pianificati e per verificare una release appena pubblicata).

## Struttura

```
Program.cs          AppController, tray icon, istanze multiple
MainWindow.xaml*    finestra widget (senza cornice, ridimensionamento a mano)
WidgetView.cs       i 5 layout e il binding dei dati
Sparkline.cs        grafici (ring buffer condiviso, 4 stili)
DeepSeekLogin.cs    accesso a platform.deepseek.com in WebView2 per il token di utilizzo
Sensors.cs          sampler: rete, CPU, RAM, disco, GPU (NVML), accent blur, PDH
WidgetConfig.cs     configurazione per widget + palette chiaro/scuro
ControlHub.cs       hub di controllo in stile impostazioni
HubTheme.cs         template WPF (pulsanti, switch, slider, combo, card)
Backdrop.cs         materiale finestra (accent blur / Mica / Acrylic)
SelfTest.cs         controlli eseguibili: HWWidget.exe --selftest
Setup/              installer standalone (progetto separato)
```

## Compilare

```powershell
dotnet build -c Release                     # app
dotnet run --project . -- --selftest        # controlli dei sensori e delle configurazioni
                                            # (include posizione/dimensioni e sezione AI)
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -o dist      # serve anche a WebView2
```

Installer standalone (include il runtime, nessun prerequisito sul PC di destinazione):

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist-sc
dotnet publish Setup/Setup.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -o installer
```

## Impostazioni

I file di configurazione stanno in `%APPDATA%\HWWidget\` (`settings.json` per il primo widget,
`settings-<id>.json` per gli altri) e si gestiscono da soli: valori fuori scala vengono corretti
al caricamento.
