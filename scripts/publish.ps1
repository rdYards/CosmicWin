# Produce a portable, per-user build: no installer, no admin, no Defender exclusions,
# no self-extracting single file. Copy the folder anywhere under your profile and run
# HyprWin.App.exe. Needs the .NET 11 Desktop Runtime on the target machine
# (winget install Microsoft.DotNet.DesktopRuntime.11), or pass -SelfContained.
param(
    [string]$Output = (Join-Path $env:LOCALAPPDATA 'Programs\HyprWin'),
    [switch]$SelfContained
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (Get-Process HyprWin.App -ErrorAction SilentlyContinue) {
    throw 'HyprWin is running. Quit it first (tray icon > Exit, or Ctrl+Alt+Shift+Q).'
}
dotnet publish (Join-Path $root 'src\HyprWin.App\HyprWin.App.csproj') `
    -c Release -r win-x64 --self-contained:$SelfContained -p:PublishReadyToRun=true -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Write-Host "Published to $Output" -ForegroundColor Green
