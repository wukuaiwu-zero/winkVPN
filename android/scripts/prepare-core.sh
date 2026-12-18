#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/../.." && pwd)"
CACHE_DIR="$ROOT_DIR/.build-cache"
JNI_DIR="$ROOT_DIR/android/app/src/main/jniLibs/arm64-v8a"

SINGBOX_VER="1.14.10"
TAR_NAME="sing-box-${SINGBOX_VER}-android-arm64.tar.gz"
URL="https://github.com/SagerNet/sing-box/releases/download/v${SINGBOX_VER}/${TAR_NAME}"

mkdir -p "$CACHE_DIR" "$JNI_DIR"

if [ ! -f "$CACHE_DIR/$TAR_NAME" ]; then
  echo "Downloading $TAR_NAME ..."
  curl -fSL --max-time 180 -o "$CACHE_DIR/$TAR_NAME" "$URL"
fi

TMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TMP_DIR"' EXIT

tar -xzf "$CACHE_DIR/$TAR_NAME" -C "$TMP_DIR"
SB_BIN="$(find "$TMP_DIR" -name "sing-box" -type f | head -n 1)"
if [ -z "$SB_BIN" ]; then
  echo "ERROR: sing-box binary not found inside $TAR_NAME" >&2
  exit 1
fi

cp "$SB_BIN" "$JNI_DIR/libwinkbox.so"
chmod 755 "$JNI_DIR/libwinkbox.so"
ls -lh "$JNI_DIR/libwinkbox.so"
