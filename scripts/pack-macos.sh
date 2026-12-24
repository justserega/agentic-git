#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
CSPROJ_PATH="$ROOT_DIR/src/Agit/Agit.csproj"

VERSION="${1:-}"
RID="${2:-}"
OUTPUT_DIR="${3:-$ROOT_DIR/dist/releases}"

if [[ -z "$VERSION" ]]; then
  VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$CSPROJ_PATH" | head -n 1 | tr -d '[:space:]')"
  VERSION="${VERSION:-0.1.0}"
fi

if [[ -z "$RID" ]]; then
  ARCH="$(uname -m)"
  if [[ "$ARCH" == "arm64" ]]; then
    RID="osx-arm64"
  else
    RID="osx-x64"
  fi
fi

if ! command -v vpk >/dev/null 2>&1; then
  echo "Velopack CLI (vpk) is not installed. Install it with: dotnet tool install -g vpk" >&2
  exit 1
fi

PUBLISH_DIR="$ROOT_DIR/dist/publish/$RID"
rm -rf "$PUBLISH_DIR"

echo "Publishing Agit v$VERSION ($RID)..."
dotnet publish "$CSPROJ_PATH" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:Version="$VERSION" \
  -o "$PUBLISH_DIR"

chmod +x "$PUBLISH_DIR/Agit"

# Stamp macOS SDK version on the .NET apphost so macOS 26+ enables native
# system-default window chrome & traffic-light button sizing (matching libAvaloniaNative).
VTOOL="$(command -v vtool || true)"
if [[ -z "$VTOOL" && -x /Library/Developer/CommandLineTools/usr/bin/vtool ]]; then
  VTOOL="/Library/Developer/CommandLineTools/usr/bin/vtool"
fi
if [[ -n "$VTOOL" ]]; then
  SDK_VER=""
  if [[ -d /Library/Developer/CommandLineTools/SDKs/MacOSX26.5.sdk ]]; then
    SDK_VER="26.5"
  elif command -v xcrun >/dev/null 2>&1; then
    SDK_VER="$(xcrun --show-sdk-version 2>/dev/null || true)"
  fi
  if [[ -n "$SDK_VER" ]]; then
    "$VTOOL" -set-build-version macos 12.0 "$SDK_VER" -replace \
      -output "$PUBLISH_DIR/Agit" "$PUBLISH_DIR/Agit"
    # Re-apply ad-hoc signature invalidated by vtool; required by Apple Silicon AMFI.
    codesign --force --sign - "$PUBLISH_DIR/Agit"
    codesign --verify --strict "$PUBLISH_DIR/Agit"
  fi
fi

# Generate Agit.icns from Assets/Agit.png
ICONSET_TMP="$ROOT_DIR/dist/Agit.iconset"
ICNS_PATH="$ROOT_DIR/dist/Agit.icns"
rm -rf "$ICONSET_TMP" "$ICNS_PATH"
mkdir -p "$ICONSET_TMP"
sips -s format png -z 128 128   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_128x128.png" >/dev/null
sips -s format png -z 256 256   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_256x256.png" >/dev/null
sips -s format png -z 512 512   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_512x512.png" >/dev/null
sips -s format png -z 1024 1024 "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_512x512@2x.png" >/dev/null

PYTHON_BIN="$(command -v python3 || true)"
if [[ -x /Library/Developer/CommandLineTools/usr/bin/python3 ]]; then
  PYTHON_BIN="/Library/Developer/CommandLineTools/usr/bin/python3"
fi
"$PYTHON_BIN" - "$ICONSET_TMP" "$ICNS_PATH" <<'PY'
import pathlib, struct, sys
iconset = pathlib.Path(sys.argv[1])
out_path = pathlib.Path(sys.argv[2])
chunks = []
for tag, name in [
    (b"ic07", "icon_128x128.png"),
    (b"ic08", "icon_256x256.png"),
    (b"ic09", "icon_512x512.png"),
    (b"ic10", "icon_512x512@2x.png"),
]:
    data = (iconset / name).read_bytes()
    chunks.append(tag + struct.pack(">I", len(data) + 8) + data)
body = b"".join(chunks)
out_path.write_bytes(b"icns" + struct.pack(">I", len(body) + 8) + body)
PY
rm -rf "$ICONSET_TMP"

mkdir -p "$OUTPUT_DIR"

echo "Packing Velopack macOS release v$VERSION ($RID) -> $OUTPUT_DIR..."
vpk pack \
  --packId Agit \
  --packVersion "$VERSION" \
  --packDir "$PUBLISH_DIR" \
  --mainExe Agit \
  --runtime "$RID" \
  --channel "$RID" \
  --packTitle Agit \
  --bundleId com.justserega.agit \
  --icon "$ICNS_PATH" \
  --outputDir "$OUTPUT_DIR"

echo "Done! Velopack macOS release artifacts written to: $OUTPUT_DIR"
