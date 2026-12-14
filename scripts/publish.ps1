# Produce a portable, per-user build: no installer, no admin, no Defender exclusions,
# no self-extracting single file. Copy the folder anywhere under your profile and run
# CosmicWin.exe. Needs the .NET 11 Desktop Runtime on the target machine
# (winget install Microsoft.DotNet.DesktopRuntime.11), or pass -SelfContained.
param(
    [string]$Output = (Join-Path $env:LOCALAPPDATA 'Programs\CosmicWin'),
    [switch]$SelfContained
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (Get-Process CosmicWin -ErrorAction SilentlyContinue) {
    throw 'CosmicWin is running. Quit it first (tray icon > Quit, or Ctrl+Alt+Shift+Q).'
}
dotnet publish (Join-Path $root 'src\CosmicWin.App\CosmicWin.App.csproj') `
    -c Release -r win-x64 --self-contained:$SelfContained -p:PublishReadyToRun=true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Write-Host "Published to $Output" -ForegroundColor Green
