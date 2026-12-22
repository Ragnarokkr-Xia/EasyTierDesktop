#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CONFIGURATION="${CONFIGURATION:-Debug}"
BACKEND_PROJECT="$REPO_ROOT/src/EasyTierDesktop.Backend/EasyTierDesktop.Backend.csproj"
APP_PROJECT="$REPO_ROOT/src/EasyTierDesktop.App/EasyTierDesktop.App.csproj"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "error: dotnet SDK was not found in PATH" >&2
    exit 1
fi

cd "$REPO_ROOT"

dotnet build "$BACKEND_PROJECT" -c "$CONFIGURATION"
dotnet build "$APP_PROJECT" -c "$CONFIGURATION"

if [ -n "${EASYTIER_DESKTOP_BACKEND:-}" ]; then
    BACKEND_BIN="$EASYTIER_DESKTOP_BACKEND"
else
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*)
            BACKEND_BIN="$REPO_ROOT/src/EasyTierDesktop.Backend/bin/$CONFIGURATION/net11.0/EasyTierDesktop.Backend.exe"
            ;;
        *)
            BACKEND_BIN="$REPO_ROOT/src/EasyTierDesktop.Backend/bin/$CONFIGURATION/net11.0/EasyTierDesktop.Backend"
            ;;
    esac
fi

if [ ! -f "$BACKEND_BIN" ]; then
    echo "error: backend executable not found: $BACKEND_BIN" >&2
    exit 1
fi

if [ -z "${EASYTIER_FFI_PATH:-}" ] && [ ! -f "$(dirname "$BACKEND_BIN")/libeasytier_ffi.so" ] && [ ! -f "$(dirname "$BACKEND_BIN")/libeasytier_ffi.dylib" ] && [ ! -f "$(dirname "$BACKEND_BIN")/easytier_ffi.dll" ]; then
    echo "warning: native EasyTier FFI library not found next to the backend; run 'bash scripts/fetch-ffi.sh' (or 'pwsh scripts/fetch-ffi.ps1' on Windows) or set EASYTIER_FFI_PATH." >&2
fi

export EASYTIER_DESKTOP_BACKEND="$BACKEND_BIN"
echo "Launching EasyTier Desktop ($CONFIGURATION) with backend: $BACKEND_BIN"
exec dotnet run --project "$APP_PROJECT" -c "$CONFIGURATION" --no-build -- "$@"
