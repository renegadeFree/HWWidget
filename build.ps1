param(
    [ValidateSet('build','test','publish','installer','all')]
    [string]$Target = 'build',
    [string]$Configuration = 'Release',
    [string]$OutputDir = (Join-Path $PSScriptRoot 'artifacts')
)

# HW Widget Next usa .NET 10 LTS. Se il SDK non e' nel PATH di sistema, lo cerca
# nella cartella per-utente preparata per questo fork.
$ErrorActionPreference = 'Stop'
$localSdk = Join-Path $env:USERPROFILE '.dotnet10'
if (Test-Path (Join-Path $localSdk 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localSdk
    $env:PATH = "$localSdk;$env:PATH"
}
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$sln = Join-Path $PSScriptRoot 'HWWidget.Next.sln'

function Invoke-Step([string]$label, [scriptblock]$action) {
    Write-Host "== $label ==" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) { throw "$label fallito (exit $LASTEXITCODE)" }
}

if ($Target -in @('build','test','publish','installer','all')) {
    Invoke-Step 'Ripristino e build Release' { & $dotnet build $sln -c $Configuration --nologo }
}
if ($Target -in @('test','all')) {
    Invoke-Step 'Test offline' { & $dotnet run --project (Join-Path $PSScriptRoot 'tests\HWWidgetNext.Tests') -c $Configuration --no-build }
}
if ($Target -in @('publish','installer','all')) {
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
    Invoke-Step 'Publish applicazione self-contained single-file' {
        & $dotnet publish (Join-Path $PSScriptRoot 'src\HWWidgetNext\HWWidgetNext.csproj') -c $Configuration -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o (Join-Path $PSScriptRoot 'dist-next')
    }
    if (Test-Path (Join-Path $PSScriptRoot 'dist-next\HWWidgetNext.exe')) {
        Copy-Item (Join-Path $PSScriptRoot 'dist-next\HWWidgetNext.exe') (Join-Path $OutputDir 'HWWidgetNext.exe') -Force
        $payloadHash = (Get-FileHash (Join-Path $PSScriptRoot 'dist-next\HWWidgetNext.exe') -Algorithm SHA256).Hash.ToLowerInvariant()
        [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'dist-next\HWWidgetNext.exe.sha256'), $payloadHash, [Text.UTF8Encoding]::new($false))
    }
}
if ($Target -in @('installer','all')) {
    if (-not (Test-Path (Join-Path $PSScriptRoot 'dist-next\HWWidgetNext.exe'))) {
        throw 'Payload mancante: eseguire prima build.ps1 -Target publish'
    }
    Invoke-Step 'Installer self-contained' {
        & $dotnet publish (Join-Path $PSScriptRoot 'src\HWWidgetNext.Setup\HWWidgetNext.Setup.csproj') -c $Configuration -r win-x64 --self-contained true `
            -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o (Join-Path $PSScriptRoot 'dist-setup')
    }
    Copy-Item (Join-Path $PSScriptRoot 'dist-setup\HWWidgetNextSetup.exe') (Join-Path $OutputDir 'HWWidgetNextSetup.exe') -Force
}
