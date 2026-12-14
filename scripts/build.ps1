# Build the solution and run every test on Windows.
#   .\scripts\build.ps1            # Debug
#   .\scripts\build.ps1 -Release
# Needs the .NET 11 SDK:  winget install Microsoft.DotNet.SDK.11
param([switch]$Release)
$ErrorActionPreference = 'Stop'
$config = if ($Release) { 'Release' } else { 'Debug' }
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue) -or -not (dotnet --list-sdks)) {
        throw 'No .NET SDK found. Install it with:  winget install Microsoft.DotNet.SDK.11'
    }
    dotnet build CosmicWin.sln -c $config --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    dotnet test CosmicWin.sln -c $config --no-build --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
} finally { Pop-Location }
