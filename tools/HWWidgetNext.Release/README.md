# HWWidgetNext.Release

Strumento console offline per generare le chiavi di firma, firmare il manifest
dell'installer e verificarlo con lo stesso verifier usato dall'applicazione.
Non effettua richieste di rete e non stampa mai la chiave privata.

## Comandi

```powershell
dotnet run --project tools\HWWidgetNext.Release -- keygen `
  --private release-keys\update-private.pem --public release-keys\update-public.pem

dotnet run --project tools\HWWidgetNext.Release -- sign `
  --version 2.0.1 --tag v2.0.1 `
  --asset artifacts\HWWidgetNextSetup.exe `
  --url https://github.com/ORG/REPO/releases/download/v2.0.1/HWWidgetNextSetup.exe `
  --feed-url https://github.com/ORG/REPO/releases/latest/download/update.json `
  --private release-keys\update-private.pem --out artifacts\update.json `
  --notes "Correzioni di sicurezza"

dotnet run --project tools\HWWidgetNext.Release -- verify `
  --manifest artifacts\update.json --public release-keys\update-public.pem `
  --feed-url https://github.com/ORG/REPO/releases/latest/download/update.json `
  --current-version 2.0.0
```

`keygen` non sovrascrive file esistenti. La chiave privata va conservata offline,
con ACL ristrette e backup cifrato; nel repository va solo la chiave pubblica.

Il `--feed-url` deve restituire **direttamente** il manifest JSON firmato (non il JSON
dei metadati di una release GitHub): l'esempio usa l'asset `update.json` pubblicato
nella release più recente. In build si incorpora lo stesso URL in `UpdateFeedUrl`
e la chiave pubblica in `UpdatePublicKeyPem`.

## Forma canonica

La firma ECDSA P-256/SHA-256 (IEEE P1363, 64 byte, base64) copre i byte UTF-8 di
`UpdateManifest.CanonicalBytes()`, cioè le righe LF in quest'ordine, compreso il
newline finale:

```text
HWWidgetNext.UpdateManifest.v1
schema=1
version=<x.y.z oppure x.y.z.w>
tag=<version oppure v+version>
assetName=HWWidgetNextSetup.exe
assetUrl=<URL https assoluto normalizzato>
sha256=<64 hex minuscoli>
size=<intero decimale>
publishedAt=<yyyy-MM-ddTHH:mm:ssZ>
notes=<base64 UTF-8 di notes, vuoto se assente>
```

Il campo `signature` del JSON non fa parte della forma canonica.

## Host ammessi per l'asset

Sempre l'host del feed. Se il feed è `github.com`, `api.github.com` o un
sottodominio di `github.com`, sono ammessi anche `github.com`,
`objects.githubusercontent.com` e `release-assets.githubusercontent.com`.
Non sono ammessi IP letterali, `localhost`, porte esplicite, userinfo o frammenti.

## Build

```powershell
$env:DOTNET_ROOT='C:\Users\Paolo\.dotnet10'; $env:PATH="C:\Users\Paolo\.dotnet10;$env:PATH"
& 'C:\Users\Paolo\.dotnet10\dotnet.exe' build tools\HWWidgetNext.Release\HWWidgetNext.Release.csproj -c Debug
```
