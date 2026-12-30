# Build, test e artefatti di HW Widget Rs (Rust + Tauri 2).
param(
    [ValidateSet('check', 'test', 'build', 'all', 'selftest', 'dist')]
    [string]$Target = 'build'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$manifest = Join-Path $root 'src-tauri\Cargo.toml'
$dist = Join-Path $root 'dist'

function Invoke-Cargo([string[]]$CargoArgs) {
    & cargo @CargoArgs
    if ($LASTEXITCODE -ne 0) { throw "cargo $($CargoArgs -join ' ') fallito (exit $LASTEXITCODE)" }
}

Push-Location $root
try {
    switch ($Target) {
        'check'    { Invoke-Cargo @('check', '--manifest-path', $manifest) }
        'test'     { Invoke-Cargo @('test', '--manifest-path', $manifest) }
        'selftest' {
            # Verifica l'artefatto di release (dist), non la build di debug.
            $exe = Join-Path $dist 'HWWidgetRs.exe'
            if (-not (Test-Path $exe)) { $exe = Join-Path $root 'src-tauri\target\release\hwwidget.exe' }
            if (-not (Test-Path $exe)) { $exe = Join-Path $root 'src-tauri\target\debug\hwwidget.exe' }
            if (-not (Test-Path $exe)) { throw 'Eseguibile assente: esegui prima -Target build' }
            & $exe --selftest
            if ($LASTEXITCODE -ne 0) { throw "selftest fallito (exit $LASTEXITCODE)" }
        }
        'build' {
            Invoke-Cargo @('build', '--release', '--manifest-path', $manifest)
            New-Item -ItemType Directory -Force -Path $dist | Out-Null
            $src = Join-Path $root 'src-tauri\target\release\hwwidget.exe'
            $dst = Join-Path $dist 'HWWidgetRs.exe'
            Copy-Item -Force $src $dst
            $hash = (Get-FileHash -Algorithm SHA256 $dst).Hash.ToLowerInvariant()
            Set-Content -Path (Join-Path $dist 'HWWidgetRs.exe.sha256') -Value $hash -Encoding ascii
            Write-Host "Artefatto: $dst"
            Write-Host "SHA-256:  $hash"
        }
        'all' {
            Invoke-Cargo @('test', '--manifest-path', $manifest)
            & $PSCommandPath -Target build
            if ($LASTEXITCODE -ne 0) { throw 'build fallita' }
            & $PSCommandPath -Target selftest
            if ($LASTEXITCODE -ne 0) { throw 'selftest fallito' }
        }
        'dist' { & $PSCommandPath -Target all }
    }
}
finally {
    Pop-Location
}
