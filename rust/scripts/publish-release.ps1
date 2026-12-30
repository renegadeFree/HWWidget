# Pubblica (o aggiorna) la release GitHub del tag indicato caricando gli asset firmati:
#   HWWidgetRs.exe, HWWidgetRs.exe.sha256, update.json
# Prerequisiti: build (-Target build), firma (scripts\sign-release.ps1), commit e tag già
# pushati su origin. Il token viene letto dal credential manager di git (niente segreti
# in chiaro nel repository o nei log). La release viene marcata come "latest".
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Tag = '',
    [string]$DistDir = (Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'dist'),
    [string]$NotesFile = '',
    [switch]$Prerelease
)

$ErrorActionPreference = 'Stop'
if (-not $Tag) { $Tag = "v$Version" }
$repo = 'renegadeFree/HWWidget'
$api = "https://api.github.com/repos/$repo"

if (-not (Test-Path -LiteralPath (Join-Path $DistDir 'HWWidgetRs.exe'))) { throw "HWWidgetRs.exe assente in $DistDir" }
if (-not (Test-Path -LiteralPath (Join-Path $DistDir 'update.json'))) { throw "update.json assente in $DistDir (esegui scripts\sign-release.ps1)" }

# Controlli di coerenza tra manifest, exe e versione richiesta.
$manifest = Get-Content -LiteralPath (Join-Path $DistDir 'update.json') -Raw | ConvertFrom-Json
$exeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $DistDir 'HWWidgetRs.exe')).Hash.ToLowerInvariant()
if ($manifest.version -ne $Version) { throw "update.json: version=$($manifest.version), atteso $Version" }
if ($manifest.sha256 -ne $exeHash) { throw 'update.json: sha256 non corrisponde a HWWidgetRs.exe (rifai la firma)' }
if ($manifest.tag -ne $Tag) { throw "update.json: tag=$($manifest.tag), atteso $Tag" }

# Token dal credential manager di git (stessa credenziale usata per il push).
$credIn = "protocol=https`nhost=github.com`n`n"
$credOut = $credIn | git credential fill 2>$null
$token = ($credOut | Where-Object { $_ -like 'password=*' } | Select-Object -First 1) -replace '^password=', ''
if (-not $token) { throw 'Credenziali GitHub non trovate in git credential manager: esegui prima un push autenticato.' }
$headers = @{ Authorization = "Bearer $token"; 'User-Agent' = 'hwwidget-release'; Accept = 'application/vnd.github+json' }

$bodyText = if ($NotesFile) { Get-Content -LiteralPath $NotesFile -Raw } elseif ($manifest.notes) { [string]$manifest.notes } else { "HW Widget Rs $Version" }

# Release esistente per il tag? Altrimenti la crea.
$release = $null
try { $release = Invoke-RestMethod "$api/releases/tags/$Tag" -Headers $headers } catch { $release = $null }
if (-not $release) {
    $payload = @{ tag_name = $Tag; name = "HW Widget Rs $Version"; body = $bodyText; draft = $false; prerelease = [bool]$Prerelease } | ConvertTo-Json -Depth 5
    $release = Invoke-RestMethod -Method Post "$api/releases" -Headers $headers -Body ([Text.Encoding]::UTF8.GetBytes($payload)) -ContentType 'application/json; charset=utf-8'
    Write-Host "Release creata: id=$($release.id) tag=$($release.tag_name)"
} else {
    Write-Host "Release esistente: id=$($release.id) tag=$($release.tag_name)"
}

# Carica (o sostituisce) i tre asset.
$assetNames = @('HWWidgetRs.exe', 'HWWidgetRs.exe.sha256', 'update.json')
$currentAssets = @()
try { $currentAssets = @((Invoke-RestMethod "$api/releases/$($release.id)/assets" -Headers $headers)) } catch { $currentAssets = @() }
foreach ($name in $assetNames) {
    $path = Join-Path $DistDir $name
    if (-not (Test-Path -LiteralPath $path)) { throw "asset mancante: $path" }
    foreach ($old in @($currentAssets | Where-Object { $_.name -eq $name })) {
        try { Invoke-RestMethod -Method Delete "$api/releases/assets/$($old.id)" -Headers $headers | Out-Null } catch { /* */ }
    }
    $ct = if ($name -like '*.json' -or $name -like '*.sha256') { 'text/plain; charset=utf-8' } else { 'application/octet-stream' }
    $up = Invoke-RestMethod -Method Post "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets?name=$name" -Headers $headers -InFile $path -ContentType $ct
    Write-Host ("  asset: {0} ({1} byte) -> {2}" -f $up.name, $up.size, $up.browser_download_url)
}

# Marca la release come "latest" (se non prerelease) e aggiorna il corpo.
$patch = @{ body = $bodyText; prerelease = [bool]$Prerelease; make_latest = if ($Prerelease) { 'false' } else { 'true' } } | ConvertTo-Json -Depth 5
$release = Invoke-RestMethod -Method Patch "$api/releases/$($release.id)" -Headers $headers -Body ([Text.Encoding]::UTF8.GetBytes($patch)) -ContentType 'application/json; charset=utf-8'
Write-Host "Pubblicata: $($release.html_url)"
Write-Host "SHA-256 exe: $exeHash"
