#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
ARCH="$(uname -m)"
if [[ "$ARCH" == "arm64" ]]; then
  RID="osx-arm64"
else
  RID="osx-x64"
fi

PUBLISH_DIR="$ROOT_DIR/src/Agit/bin/Release/net10.0/$RID/publish"
APP_BUNDLE="$ROOT_DIR/dist/Agit.app"

dotnet publish "$ROOT_DIR/src/Agit/Agit.csproj" -c Release -r "$RID" --self-contained true

rm -rf "$APP_BUNDLE"
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"
cp -R "$PUBLISH_DIR/." "$APP_BUNDLE/Contents/MacOS/"
chmod +x "$APP_BUNDLE/Contents/MacOS/Agit"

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
      -output "$APP_BUNDLE/Contents/MacOS/Agit" "$APP_BUNDLE/Contents/MacOS/Agit"
  fi
fi

# Generate Agit.icns from Assets/Agit.png
ICONSET_TMP="$ROOT_DIR/dist/Agit.iconset"
rm -rf "$ICONSET_TMP"
mkdir -p "$ICONSET_TMP"
sips -s format png -z 128 128   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_128x128.png" >/dev/null
sips -s format png -z 256 256   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_256x256.png" >/dev/null
sips -s format png -z 512 512   "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_512x512.png" >/dev/null
sips -s format png -z 1024 1024 "$ROOT_DIR/src/Agit/Assets/Agit.png" --out "$ICONSET_TMP/icon_512x512@2x.png" >/dev/null

PYTHON_BIN="$(command -v python3 || true)"
if [[ -x /Library/Developer/CommandLineTools/usr/bin/python3 ]]; then
  PYTHON_BIN="/Library/Developer/CommandLineTools/usr/bin/python3"
fi
"$PYTHON_BIN" - "$ICONSET_TMP" "$APP_BUNDLE/Contents/Resources/Agit.icns" <<'PY'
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

cat > "$APP_BUNDLE/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>Agit</string>
    <key>CFBundleDisplayName</key>
    <string>Agit</string>
    <key>CFBundleIdentifier</key>
    <string>com.justserega.agit</string>
    <key>CFBundleVersion</key>
    <string>0.1.0</string>
    <key>CFBundleShortVersionString</key>
    <string>0.1.0</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleExecutable</key>
    <string>Agit</string>
    <key>CFBundleIconFile</key>
    <string>Agit.icns</string>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>NSSupportsAutomaticGraphicsSwitching</key>
    <true/>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$APP_BUNDLE"
codesign --verify --deep --strict "$APP_BUNDLE"

if [[ "${1:-}" == "--install" ]]; then
  rm -rf /Applications/Agit.app
  cp -R "$APP_BUNDLE" /Applications/Agit.app
  codesign --verify --deep --strict /Applications/Agit.app
  echo "Installed /Applications/Agit.app"
else
  echo "Built $APP_BUNDLE"
fi
