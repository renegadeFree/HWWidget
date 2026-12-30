# Installa HW Widget Rs per l'utente corrente (nessun privilegio admin):
#   %LOCALAPPDATA%\Programs\HWWidgetRs\HWWidgetRs.exe
# + collegamento nel menu Start, avvio con Windows (HKCU Run), avvio dell'app.
# I dati restano in %LOCALAPPDATA%\HWWidgetRs (non vengono toccati).
param(
    [string]$Exe = (Join-Path (Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)) 'dist\HWWidgetRs.exe'),
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\HWWidgetRs'),
    [switch]$NoShortcut,
    [switch]$NoAutostart,
    [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $Exe)) { throw "Eseguibile non trovato: $Exe (esegui prima build.ps1 -Target build)" }
$src = (Resolve-Path -LiteralPath $Exe).Path
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
$installAbs = (Resolve-Path -LiteralPath $InstallDir).Path
$target = Join-Path $installAbs 'HWWidgetRs.exe'

# Chiude un'eventuale istanza in esecuzione (il profilo dati non viene toccato).
Get-Process HWWidgetRs -ErrorAction SilentlyContinue | ForEach-Object {
    try { $_.CloseMainWindow() | Out-Null } catch { /* */ }
}
Start-Sleep -Milliseconds 400
Get-Process HWWidgetRs -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600

$srcDir = (Resolve-Path -LiteralPath (Split-Path -Parent $src)).Path
if ($srcDir -ne $installAbs) {
    Copy-Item -LiteralPath $src -Destination $target -Force
}
# Eventuale residuo di un aggiornamento precedente.
$old = Join-Path $installAbs 'HWWidgetRs.old.exe'
if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue }

if (-not $NoShortcut) {
    $ws = New-Object -ComObject WScript.Shell
    $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'HW Widget Rs.lnk'
    $sc = $ws.CreateShortcut($lnk)
    $sc.TargetPath = $target
    $sc.WorkingDirectory = $installAbs
    $sc.IconLocation = "$target,0"
    $sc.Description = 'HW Widget Rs - monitor di sistema'
    $sc.Save()
    Write-Host "Collegamento: $lnk"
}

if (-not $NoAutostart) {
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    if (-not (Test-Path $runKey)) { New-Item -Path $runKey -Force | Out-Null }
    Set-ItemProperty -Path $runKey -Name 'HWWidgetRs' -Value ('"' + $target + '"')
    Write-Host "Autostart:    $target"
}

$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash.ToLowerInvariant()
Write-Host "Installato:   $target"
Write-Host "SHA-256:      $hash"

if (-not $NoLaunch) {
    Start-Process -FilePath $target | Out-Null
    Write-Host 'Avviato.'
}
