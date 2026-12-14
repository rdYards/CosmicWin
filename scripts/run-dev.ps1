# Build and run a development copy of CosmicWin, unelevated and isolated from any installed copy:
#   - uses dev\cosmicwin.dev.toml (created from the built-in defaults on first run)
#   - uses its own IPC pipe (COSMICWIN_INSTANCE=dev)
# Escape hatch while it runs:  Ctrl+Alt+Shift+Q  quits and restores every window.
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app  = Join-Path $root 'src\CosmicWin.App\CosmicWin.App.csproj'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning 'This shell is elevated. CosmicWin is meant to run unelevated; start it from a normal terminal.'
}

if (-not $NoBuild) {
    dotnet build $app -c Debug --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
}

$env:COSMICWIN_INSTANCE = 'dev'
$env:COSMICWIN_CONFIG   = Join-Path $root 'dev\cosmicwin.dev.toml'
Write-Host "Config: $env:COSMICWIN_CONFIG"
Write-Host 'Panic key: Ctrl+Alt+Shift+Q (quit and restore all windows)' -ForegroundColor Yellow
dotnet run --project $app -c Debug --no-build
