#!/usr/bin/env bash
set -euo pipefail

VERSION="${EASYTIER_VERSION:-v2.7.2}"
REPO_URL="${EASYTIER_REPO_URL:-https://github.com/EasyTier/EasyTier.git}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
NATIVE_DIR="$REPO_ROOT/native"
BUILD_DIR="${EASYTIER_FFI_BUILD_DIR:-$NATIVE_DIR/.easytier-ffi-build}"
TARGET_DIR="${EASYTIER_FFI_TARGET_DIR:-$BUILD_DIR/target}"

case "$(uname -s)" in
    Linux*)
        LIB_NAME="libeasytier_ffi.so"
        ;;
    Darwin*)
        LIB_NAME="libeasytier_ffi.dylib"
        ;;
    MINGW*|MSYS*|CYGWIN*)
        LIB_NAME="easytier_ffi.dll"
        ;;
    *)
        echo "error: unsupported operating system: $(uname -s)" >&2
        exit 1
        ;;
esac

for tool in git cargo rustc; do
    if ! command -v "$tool" >/dev/null 2>&1; then
        echo "error: required build tool not found in PATH: $tool" >&2
        exit 1
    fi
done

if [ ! -d "$BUILD_DIR/.git" ]; then
    mkdir -p "$BUILD_DIR"
    git init -q "$BUILD_DIR"
    git -C "$BUILD_DIR" remote add origin "$REPO_URL"
else
    git -C "$BUILD_DIR" remote set-url origin "$REPO_URL"
fi

echo "Fetching EasyTier $VERSION from $REPO_URL"
git -C "$BUILD_DIR" fetch --depth=1 --force origin "$VERSION"
COMMIT="$(git -C "$BUILD_DIR" rev-parse FETCH_HEAD)"
CURRENT_COMMIT="$(git -C "$BUILD_DIR" rev-parse -q --verify HEAD || true)"
if [ "$CURRENT_COMMIT" != "$COMMIT" ]; then
    git -C "$BUILD_DIR" checkout -q --detach FETCH_HEAD
fi
SOURCE_VERSION="$(sed -n 's/^version = "\([^"]*\)"/\1/p' "$BUILD_DIR/easytier/Cargo.toml" | head -n 1)"
echo "Building easytier-ffi from EasyTier $SOURCE_VERSION ($COMMIT)"

# EasyTier's .cargo/config.toml forces the mold linker on Linux. Fall back to
# lld/bfd when mold is not installed so local builds also work out of the box.
TARGET_TRIPLE="$(rustc -vV | awk '/^host:/ { print $2 }')"
TARGET_ENV_NAME="CARGO_TARGET_$(printf '%s' "$TARGET_TRIPLE" | tr '[:lower:]-' '[:upper:]_')_RUSTFLAGS"
if [ -z "${!TARGET_ENV_NAME:-}" ] && ! command -v mold >/dev/null 2>&1; then
    case "$(uname -s)" in
        Linux*)
            if command -v ld.lld >/dev/null 2>&1; then
                export "$TARGET_ENV_NAME=-C link-arg=-fuse-ld=lld"
            elif command -v ld.bfd >/dev/null 2>&1; then
                export "$TARGET_ENV_NAME=-C link-arg=-fuse-ld=bfd"
            fi
            ;;
    esac
fi

export CARGO_TARGET_DIR="$TARGET_DIR"
(
    cd "$BUILD_DIR"
    cargo build --release --package easytier-ffi
)

LIB_PATH="$TARGET_DIR/release/$LIB_NAME"
if [ ! -f "$LIB_PATH" ]; then
    echo "error: build output not found: $LIB_PATH" >&2
    exit 1
fi

mkdir -p "$NATIVE_DIR"
cp "$LIB_PATH" "$NATIVE_DIR/$LIB_NAME"
chmod +x "$NATIVE_DIR/$LIB_NAME"

if [ "$LIB_NAME" = "easytier_ffi.dll" ]; then
    case "$TARGET_TRIPLE" in
        x86_64*) THIRD_PARTY_ARCH="x86_64" ;;
        i686*|i586*) THIRD_PARTY_ARCH="i686" ;;
        aarch64*) THIRD_PARTY_ARCH="arm64" ;;
        *) THIRD_PARTY_ARCH="" ;;
    esac

    THIRD_PARTY_DIR="$BUILD_DIR/easytier/third_party/$THIRD_PARTY_ARCH"
    if [ -n "$THIRD_PARTY_ARCH" ] && [ -d "$THIRD_PARTY_DIR" ]; then
        for runtime_file in "$THIRD_PARTY_DIR"/*.dll "$THIRD_PARTY_DIR"/*.sys; do
            if [ -f "$runtime_file" ]; then
                cp "$runtime_file" "$NATIVE_DIR/"
            fi
        done
    fi
fi

if command -v sha256sum >/dev/null 2>&1; then
    CHECKSUM="$(sha256sum "$NATIVE_DIR/$LIB_NAME" | awk '{ print $1 }')"
else
    CHECKSUM="$(shasum -a 256 "$NATIVE_DIR/$LIB_NAME" | awk '{ print $1 }')"
fi

echo "Installed $LIB_NAME (EasyTier $SOURCE_VERSION, $COMMIT) to $NATIVE_DIR/$LIB_NAME"
echo "SHA-256: $CHECKSUM"
