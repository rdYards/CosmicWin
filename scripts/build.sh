#!/usr/bin/env bash
# Compile the whole solution (including the Windows-only WPF app) to catch build errors
# from WSL. The app cannot run here; use scripts/run-dev.ps1 on Windows for that.
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh
exec dotnet build CosmicWin.sln --nologo -v quiet "$@"
