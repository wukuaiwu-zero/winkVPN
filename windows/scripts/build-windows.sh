#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/../.." && pwd)"
CACHE_DIR="$ROOT_DIR/.build-cache"
ASSETS_DIR="$ROOT_DIR/windows/src/WinkVPN.Windows/Assets"
DIST_DIR="$ROOT_DIR/dist"
PUBLISH_DIR="$CACHE_DIR/publish-win-x64"

SINGBOX_VER="1.14.10"
SINGBOX_ZIP="sing-box-${SINGBOX_VER}-windows-amd64.zip"
SINGBOX_URL="https://github.com/SagerNet/sing-box/releases/download/v${SINGBOX_VER}/${SINGBOX_ZIP}"

WINTUN_VER="0.14.1"
WINTUN_ZIP="wintun-${WINTUN_VER}.zip"
WINTUN_URL="https://www.wintun.net/builds/${WINTUN_ZIP}"

# Locate .NET 10 SDK (supports macOS Homebrew keg-only dotnet@10, Linux, and GitHub Actions)
if ! command -v dotnet >/dev/null 2>&1; then
  for candidate in /opt/homebrew/opt/dotnet@10/bin /usr/local/opt/dotnet@10/bin "$HOME/.dotnet"; do
    if [ -x "$candidate/dotnet" ]; then
      export PATH="$candidate:$PATH"
      break
    fi
  done
fi

if ! command -v dotnet >/dev/null 2>&1; then
  echo "ERROR: dotnet SDK (.NET 10) not found in PATH" >&2
  exit 1
fi

mkdir -p "$CACHE_DIR" "$ASSETS_DIR" "$DIST_DIR"

download_atomic() {
  local url="$1"
  local dest="$2"
  local max_time="$3"
  if [ -f "$dest" ]; then
    return 0
  fi
  echo "Downloading $(basename "$dest") ..."
  local part="${dest}.part.$$"
  trap 'rm -f "$part"' RETURN
  curl -fSL --retry 3 --retry-delay 2 --max-time "$max_time" -o "$part" "$url"
  mv -f "$part" "$dest"
}

download_atomic "$SINGBOX_URL" "$CACHE_DIR/$SINGBOX_ZIP" 180
download_atomic "$WINTUN_URL" "$CACHE_DIR/$WINTUN_ZIP" 120

TMP_EXTRACT="$(mktemp -d)"
trap 'rm -rf "$TMP_EXTRACT"' EXIT

unzip -q -o "$CACHE_DIR/$SINGBOX_ZIP" -d "$TMP_EXTRACT/sb"
SB_EXE="$(find "$TMP_EXTRACT/sb" -name "sing-box.exe" | head -n 1)"
if [ -z "$SB_EXE" ]; then
  echo "ERROR: sing-box.exe not found inside $SINGBOX_ZIP" >&2
  exit 1
fi
# Use -n so gzip omits variable timestamps and produces deterministic SHA-256 across rebuilds.
gzip -9 -n -c "$SB_EXE" > "$ASSETS_DIR/sing-box.exe.gz"

unzip -q -o "$CACHE_DIR/$WINTUN_ZIP" -d "$TMP_EXTRACT/wt"
WT_DLL="$TMP_EXTRACT/wt/wintun/bin/amd64/wintun.dll"
if [ ! -f "$WT_DLL" ]; then
  WT_DLL="$(find "$TMP_EXTRACT/wt" -path "*amd64*wintun.dll" | head -n 1)"
fi
if [ -z "$WT_DLL" ] || [ ! -f "$WT_DLL" ]; then
  echo "ERROR: amd64 wintun.dll not found inside $WINTUN_ZIP" >&2
  exit 1
fi
gzip -9 -n -c "$WT_DLL" > "$ASSETS_DIR/wintun.dll.gz"

echo "Publishing native C# WPF single-file WinkVPN.exe (.NET $(dotnet --version)) ..."
rm -rf "$PUBLISH_DIR"
dotnet publish "$ROOT_DIR/windows/src/WinkVPN.Windows/WinkVPN.Windows.csproj" \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:DebugType=none \
  -o "$PUBLISH_DIR"

cp -f "$PUBLISH_DIR/WinkVPN.exe" "$DIST_DIR/WinkVPN.exe"
ls -lh "$DIST_DIR/WinkVPN.exe"
file "$DIST_DIR/WinkVPN.exe" || true
