# Build and run a development copy of HyprWin, unelevated and isolated from any installed copy:
#   - uses dev\hyprwin.dev.toml (created from the built-in defaults on first run)
#   - uses its own IPC pipe (HYPRWIN_INSTANCE=dev)
# Escape hatch while it runs:  Ctrl+Alt+Shift+Q  quits and restores every window.
param([switch]$NoBuild)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app  = Join-Path $root 'src\HyprWin.App\HyprWin.App.csproj'

$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (([Security.Principal.WindowsPrincipal]$identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Warning 'This shell is elevated. HyprWin is meant to run unelevated; start it from a normal terminal.'
}

if (-not $NoBuild) {
    dotnet build $app -c Debug --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
}

$env:HYPRWIN_INSTANCE = 'dev'
$env:HYPRWIN_CONFIG   = Join-Path $root 'dev\hyprwin.dev.toml'
Write-Host "Config: $env:HYPRWIN_CONFIG"
Write-Host 'Panic key: Ctrl+Alt+Shift+Q (quit and restore all windows)' -ForegroundColor Yellow
dotnet run --project $app -c Debug --no-build
