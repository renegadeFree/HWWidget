#requires -Version 7.0
<#
.SYNOPSIS
  Prepara gli asset firmati di una release di HW Widget Rs.

.DESCRIPTION
  Genera in -OutDir:
    - update.json          manifest firmato (ECDSA P-256 / SHA-256, firma IEEE P1363 r||s)
    - HWWidgetRs.exe.sha256  "<sha256 esadecimale minuscolo>\r\n"

  La chiave privata NON deve mai finire nel repository. Default:
  %USERPROFILE%\.hwwidget\release-key.pem (PKCS#8 PEM, ECDSA P-256).
  Se manca viene creata automaticamente; con -NewKey viene rigenerata.
  La copia di backup e' release-key.backup.pem nella stessa cartella.

  Stringa canonica firmata (UTF-8, LF, nessuno spazio extra):
    hwwidget-update-v1
    <version>
    <sha256>
    <size>
    <asset>

.PARAMETER Exe
  Percorso di HWWidgetRs.exe da firmare (obbligatorio).

.PARAMETER Version
  Versione x.y.z (obbligatoria).

.PARAMETER Notes
  Testo delle note di rilascio (default "HW Widget Rs <version>").

.PARAMETER Tag
  Tag della release (default "v<Version>").

.PARAMETER OutDir
  Cartella di output (default: cartella dell'eseguibile).

.PARAMETER KeyPath
  Chiave privata PKCS#8 PEM (default: %USERPROFILE%\.hwwidget\release-key.pem).

.PARAMETER NewKey
  Rigenera la chiave privata (solo se richiesto esplicitamente; sovrascrive anche il backup).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes,
    [string]$Tag,
    [string]$OutDir,
    [string]$KeyPath,
    [switch]$NewKey
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Fail([string]$Message) {
    throw "sign-release: $Message"
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$sha256Alg = [System.Security.Cryptography.HashAlgorithmName]::SHA256
$p1363 = [System.Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation

# --- Validazione argomenti -------------------------------------------------
if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    Fail "versione non valida '$Version' (atteso x.y.z, es. 2.2.0)"
}
$exeItem = Get-Item -LiteralPath $Exe -ErrorAction SilentlyContinue
if ($null -eq $exeItem -or $exeItem.PSIsContainer) {
    Fail "eseguibile non trovato: $Exe"
}
if ($exeItem.Name -ne 'HWWidgetRs.exe') {
    Fail "l'eseguibile deve chiamarsi HWWidgetRs.exe (trovato '$($exeItem.Name)')"
}
$exePath = $exeItem.FullName

$asset = 'HWWidgetRs.exe'
if (-not $Tag) { $Tag = "v$Version" }
if (-not $Notes) { $Notes = "HW Widget Rs $Version" }
if (-not $OutDir) { $OutDir = Split-Path -Parent $exePath }
else { $OutDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir) }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null

if (-not $KeyPath) {
    $KeyPath = Join-Path (Join-Path $env:USERPROFILE '.hwwidget') 'release-key.pem'
} else {
    $KeyPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($KeyPath)
}
$keyDir = Split-Path -Parent $KeyPath
$backupPath = Join-Path $keyDir 'release-key.backup.pem'

# --- Chiave privata (mai stampata, mai nel repo) --------------------------
$me = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
function Restrict-Acl([string]$Path, [string]$Rights) {
    try {
        & icacls $Path /inheritance:r /grant:r "${me}:$Rights" 2>$null | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "icacls ha restituito $LASTEXITCODE" }
    } catch {
        Write-Warning "ACL non ristretta su ${Path}: $($_.Exception.Message)"
    }
}

$createdKey = $false
if ($NewKey -or -not (Test-Path -LiteralPath $KeyPath)) {
    New-Item -ItemType Directory -Path $keyDir -Force | Out-Null
    Restrict-Acl $keyDir '(OI)(CI)F'
    $gen = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve+NamedCurves]::nistP256)
    try {
        $pem = $gen.ExportPkcs8PrivateKeyPem()
    } finally {
        $gen.Dispose()
    }
    [System.IO.File]::WriteAllText($KeyPath, $pem, $utf8NoBom)
    try { & icacls $KeyPath /inheritance:r /grant:r "${me}:F" 2>$null | Out-Null } catch { Write-Warning "ACL non ristretta su ${KeyPath}: $($_.Exception.Message)" }
    if (Test-Path -LiteralPath $backupPath) { Remove-Item -LiteralPath $backupPath -Force }
    $createdKey = $true
    Write-Host "chiave privata generata: $KeyPath"
}
if ($createdKey -or -not (Test-Path -LiteralPath $backupPath)) {
    Copy-Item -LiteralPath $KeyPath -Destination $backupPath -Force
    try { & icacls $backupPath /inheritance:r /grant:r "${me}:F" 2>$null | Out-Null } catch { Write-Warning "ACL non ristretta su ${backupPath}: $($_.Exception.Message)" }
}

$ecdsa = [System.Security.Cryptography.ECDsa]::Create()
try {
    $ecdsa.ImportFromPem([System.IO.File]::ReadAllText($KeyPath))
    $pub = $ecdsa.ExportParameters($false)
    if ($ecdsa.KeySize -ne 256 -or $null -eq $pub.Curve.Oid -or $pub.Curve.Oid.Value -ne '1.2.840.10045.3.1.7') {
        Fail "la chiave in $KeyPath non e' una ECDSA P-256 valida"
    }
    if ($pub.Q.X.Length -ne 32 -or $pub.Q.Y.Length -ne 32) {
        Fail "coordinate pubbliche P-256 inattese (X=$($pub.Q.X.Length) Y=$($pub.Q.Y.Length) byte)"
    }

    # --- Hash e campi del manifest ----------------------------------------
    $exeBytes = [System.IO.File]::ReadAllBytes($exePath)
    $sha256 = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($exeBytes)).ToLowerInvariant()
    $size = [int64]$exeBytes.Length
    $published = [DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [System.Globalization.CultureInfo]::InvariantCulture)

    $canonical = @('hwwidget-update-v1', $Version, $sha256, "$size", $asset) -join "`n"
    $canonBytes = $utf8NoBom.GetBytes($canonical)

    $sigBytes = $ecdsa.SignData($canonBytes, $sha256Alg, $p1363)
    if ($sigBytes.Length -ne 64) {
        Fail "firma P1363 di lunghezza inattesa ($($sigBytes.Length) byte, attesi 64)"
    }
    if (-not $ecdsa.VerifyData($canonBytes, $sigBytes, $sha256Alg, $p1363)) {
        Fail "autoverifica della firma appena generata fallita"
    }
    $signature = [Convert]::ToHexString($sigBytes).ToLowerInvariant()

    # --- Scrittura output ---------------------------------------------------
    $outJson = Join-Path $OutDir 'update.json'
    $outSha = Join-Path $OutDir 'HWWidgetRs.exe.sha256'
    $manifest = [ordered]@{
        schema    = 1
        version   = $Version
        tag       = $Tag
        published = $published
        asset     = $asset
        size      = $size
        sha256    = $sha256
        signature = $signature
        notes     = $Notes
    }
    $json = ($manifest | ConvertTo-Json -Depth 4) + "`n"
    [System.IO.File]::WriteAllText($outJson, $json, $utf8NoBom)
    [System.IO.File]::WriteAllText($outSha, "$sha256`r`n", $utf8NoBom)

    # --- Autoverifica rileggendo gli output -------------------------------
    $re = Get-Content -LiteralPath $outJson -Raw | ConvertFrom-Json
    $reCanon = @('hwwidget-update-v1', [string]$re.version, [string]$re.sha256, [string]$re.size, [string]$re.asset) -join "`n"
    $reSig = [Convert]::FromHexString([string]$re.signature)
    if (-not $ecdsa.VerifyData($utf8NoBom.GetBytes($reCanon), $reSig, $sha256Alg, $p1363)) {
        Fail "autoverifica del manifest riletto fallita"
    }
    if ([string]$re.sha256 -ne (Get-Content -LiteralPath $outSha -Raw).Trim()) {
        Fail "autoverifica del file .sha256 fallita"
    }

    # --- Impronta chiave pubblica (blob ECS1|32|X|Y come CNG) -------------
    $blob = [byte[]](0x45, 0x43, 0x53, 0x31, 0x20, 0x00, 0x00, 0x00) + $pub.Q.X + $pub.Q.Y
    $xHex = [Convert]::ToHexString($pub.Q.X).ToLowerInvariant()
    $yHex = [Convert]::ToHexString($pub.Q.Y).ToLowerInvariant()
    $fingerprint = [Convert]::ToHexString([System.Security.Cryptography.SHA256]::HashData($blob)).ToLowerInvariant()

    Write-Host "version:     $Version"
    Write-Host "tag:         $Tag"
    Write-Host "published:   $published"
    Write-Host "sha256:      $sha256"
    Write-Host "size:        $size"
    Write-Host "update.json: $outJson"
    Write-Host "sha256 file: $outSha"
    Write-Host "key (privata, NON nel repo): $KeyPath"
    Write-Host "pubkey X:    $xHex"
    Write-Host "pubkey Y:    $yHex"
    Write-Host "fingerprint: $fingerprint"
} finally {
    $ecdsa.Dispose()
}
