#!/usr/bin/env bash
# Fast inner loop: run the OS-independent layout tests (works in WSL/Linux and Git Bash).
# Extra arguments go to `dotnet test`, e.g.  scripts/test.sh --filter Stack
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh
exec dotnet test tests/CosmicWin.Layout.Tests --nologo -v quiet "$@"
