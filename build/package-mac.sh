#!/usr/bin/env bash
# Builds NeatDesk.app and a drag-to-install .dmg for Apple Silicon (arm64) and Intel (x64) Macs.
# Usage: build/package-mac.sh [version]      Output: dist/NeatDesk-<version>-mac-<arch>.dmg
set -euo pipefail

VERSION="${1:-1.0.0}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DIST="$ROOT/dist"
PROJECT="$ROOT/src/NeatDesk.Mac/NeatDesk.Mac.csproj"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
command -v dotnet >/dev/null || export PATH="$HOME/.dotnet:$PATH"

rm -rf "$DIST"
mkdir -p "$DIST"

for ARCH in arm64 x64; do
  RID="osx-$ARCH"
  OUT="$DIST/publish-$ARCH"
  APP="$DIST/$ARCH/NeatDesk.app"
  echo "==> Publishing $RID"
  dotnet publish "$PROJECT" -c Release -r "$RID" --self-contained true -p:Version="$VERSION" -o "$OUT" -v quiet

  echo "==> Assembling $APP"
  mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
  cp -R "$OUT/." "$APP/Contents/MacOS/"
  cp "$ROOT/build/NeatDesk.icns" "$APP/Contents/Resources/NeatDesk.icns"
  sed -e "s/__VERSION__/$VERSION/g" "$ROOT/build/Info.plist" > "$APP/Contents/Info.plist"
  chmod +x "$APP/Contents/MacOS/NeatDesk"

  # Ad-hoc signature: required for Apple Silicon to launch the app at all. Not notarized.
  codesign --force --deep --sign - --entitlements "$ROOT/build/NeatDesk.entitlements" \
    --options runtime "$APP"

  echo "==> Creating DMG"
  STAGE="$DIST/dmg-$ARCH"
  mkdir -p "$STAGE"
  cp -R "$APP" "$STAGE/"
  ln -s /Applications "$STAGE/Applications"
  cp "$ROOT/package/README-mac.txt" "$STAGE/Read Me.txt"
  hdiutil create -volname "NeatDesk $VERSION" -srcfolder "$STAGE" -ov -format UDZO \
    "$DIST/NeatDesk-$VERSION-mac-$ARCH.dmg" >/dev/null
  rm -rf "$STAGE" "$OUT"
done

(cd "$DIST" && shasum -a 256 NeatDesk-*.dmg > SHA256-mac.txt)
echo "==> Done"
ls -lh "$DIST"/*.dmg
cat "$DIST/SHA256-mac.txt"
