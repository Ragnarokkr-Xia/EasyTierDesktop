#!/usr/bin/env bash
set -euo pipefail

VERSION="${EASYTIER_FFI_VERSION:-2.7.1}"
BASE_URL="${EASYTIER_FFI_BASE_URL:-https://github.com/710850609/easytier-ffi/releases/download}"
BASE_URL="${BASE_URL%/}"

case "$(uname -s)" in
    Linux*)
        PLATFORM="linux"
        LIB_NAME="libeasytier_ffi.so"
        ;;
    Darwin*)
        PLATFORM="macos"
        LIB_NAME="libeasytier_ffi.dylib"
        ;;
    *)
        echo "error: unsupported operating system: $(uname -s)" >&2
        exit 1
        ;;
esac

case "$(uname -m)" in
    x86_64|amd64)
        ARCH="x86_64"
        ;;
    arm64|aarch64)
        ARCH="aarch64"
        ;;
    *)
        echo "error: unsupported architecture: $(uname -m)" >&2
        exit 1
        ;;
esac

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
NATIVE_DIR="$REPO_ROOT/native"

URL="$BASE_URL/v$VERSION/easytier-ffi-$PLATFORM-$ARCH-v$VERSION.tar.gz"
TMP_DIR="$(mktemp -d)"
cleanup() {
    rm -rf "$TMP_DIR"
}
trap cleanup EXIT

ARCHIVE="$TMP_DIR/easytier-ffi.tar.gz"
EXTRACT_DIR="$TMP_DIR/extract"
mkdir -p "$EXTRACT_DIR"

echo "Downloading $URL"
if ! curl -fL --retry 3 -o "$ARCHIVE" "$URL"; then
    echo "error: failed to download $URL" >&2
    exit 1
fi

if ! tar -xzf "$ARCHIVE" -C "$EXTRACT_DIR"; then
    echo "error: failed to extract $ARCHIVE" >&2
    exit 1
fi

LIB_PATH="$(find "$EXTRACT_DIR" -type f -name "$LIB_NAME" -print -quit)"
if [ -z "$LIB_PATH" ]; then
    echo "error: $LIB_NAME not found in archive from $URL" >&2
    exit 1
fi

SIDECAR="$LIB_PATH.sha256"
if [ ! -f "$SIDECAR" ]; then
    echo "error: checksum sidecar not found: $SIDECAR" >&2
    exit 1
fi

EXPECTED="$(tr -d '\r' < "$SIDECAR" | awk 'NF { print $1; exit }')"
if ! printf '%s' "$EXPECTED" | grep -Eq '^[0-9a-fA-F]{64}$'; then
    echo "error: invalid SHA-256 in $SIDECAR" >&2
    exit 1
fi

if command -v sha256sum >/dev/null 2>&1; then
    ACTUAL="$(sha256sum "$LIB_PATH" | awk '{ print $1 }')"
elif command -v shasum >/dev/null 2>&1; then
    ACTUAL="$(shasum -a 256 "$LIB_PATH" | awk '{ print $1 }')"
else
    echo "error: neither sha256sum nor shasum is available for checksum verification" >&2
    exit 1
fi

EXPECTED_LOWER="$(printf '%s' "$EXPECTED" | tr 'A-F' 'a-f')"
ACTUAL_LOWER="$(printf '%s' "$ACTUAL" | tr 'A-F' 'a-f')"
if [ "$EXPECTED_LOWER" != "$ACTUAL_LOWER" ]; then
    echo "error: SHA-256 mismatch for $LIB_NAME" >&2
    echo "  expected: $EXPECTED_LOWER" >&2
    echo "  actual:   $ACTUAL_LOWER" >&2
    exit 1
fi

mkdir -p "$NATIVE_DIR"
cp "$LIB_PATH" "$NATIVE_DIR/$LIB_NAME"
chmod +x "$NATIVE_DIR/$LIB_NAME"
echo "Installed $LIB_NAME (v$VERSION, $PLATFORM/$ARCH) to $NATIVE_DIR/$LIB_NAME"
