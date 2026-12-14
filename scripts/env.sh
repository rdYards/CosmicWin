# Source this to use the user-local .NET SDK in WSL:  source scripts/env.sh
export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
# Run without ICU when the distro has none installed.
if ! ldconfig -p 2>/dev/null | grep -q libicuuc; then
  export DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1
fi
# Older .NET only probes for OpenSSL 1.x/3; point it at 4 on distros that ship only that.
if ! ldconfig -p 2>/dev/null | grep -q 'libssl.so.3' && ldconfig -p 2>/dev/null | grep -q 'libssl.so.4'; then
  export CLR_OPENSSL_VERSION_OVERRIDE=4
fi
