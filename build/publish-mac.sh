#!/bin/sh
# Builds SyncBridge.app for macOS. Run this ON A MAC with the .NET 8 SDK installed
# (https://dotnet.microsoft.com/download/dotnet/8.0):
#
#   sh build/publish-mac.sh            # Apple Silicon (M1/M2/M3/M4)
#   sh build/publish-mac.sh osx-x64    # Intel Macs
#
# Output: dist/SyncBridge.app and dist/SyncBridge-<version>-macos-<arch>.dmg
# The disk image shows SyncBridge next to an Applications shortcut (drag to install) and an
# "Uninstall SyncBridge" script. The app is signed "ad hoc" (no Apple Developer account), so on a
# Mac that downloaded it, macOS blocks the first open: open it once, then go to System Settings >
# Privacy & Security and click "Open Anyway". Copies built on the Mac itself open normally.
#
# Already built the Mac files elsewhere (for example on Windows with
# "dotnet publish -r osx-arm64 --self-contained -p:UseAppHost=true")? Package them without .NET on the Mac:
#   PREBUILT=/path/to/publish-folder sh build/publish-mac.sh osx-arm64
set -e
RID="${1:-osx-arm64}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DIST="$ROOT/dist"
PUB="$DIST/publish-$RID"
APP="$DIST/SyncBridge.app"
VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$ROOT/Directory.Build.props")"

rm -rf "$APP"
if [ -n "$PREBUILT" ]; then
  PUB="$PREBUILT"
  echo "Packaging files built elsewhere: $PUB"
else
  rm -rf "$PUB"
  dotnet publish "$ROOT/src/SyncBridge.Desktop/SyncBridge.Desktop.csproj" \
    -c Release -r "$RID" --self-contained true -p:UseAppHost=true -p:DebugType=none -o "$PUB"
fi

mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUB/." "$APP/Contents/MacOS/"
chmod +x "$APP/Contents/MacOS/SyncBridge"

# Icon: build an .icns from the 256 px PNG.
ICONSET="$DIST/syncbridge.iconset"
rm -rf "$ICONSET" && mkdir -p "$ICONSET"
SRC="$ROOT/src/SyncBridge.Desktop/Assets/syncbridge.png"
for s in 16 32 64 128 256; do sips -z $s $s "$SRC" --out "$ICONSET/icon_${s}x${s}.png" >/dev/null; done
cp "$ICONSET/icon_32x32.png" "$ICONSET/icon_16x16@2x.png"
cp "$ICONSET/icon_64x64.png" "$ICONSET/icon_32x32@2x.png"
cp "$ICONSET/icon_256x256.png" "$ICONSET/icon_128x128@2x.png"
rm "$ICONSET/icon_64x64.png"
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/syncbridge.icns"
rm -rf "$ICONSET"

cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>SyncBridge</string>
  <key>CFBundleDisplayName</key><string>SyncBridge</string>
  <key>CFBundleIdentifier</key><string>com.syncbridge.app</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleExecutable</key><string>SyncBridge</string>
  <key>CFBundleIconFile</key><string>syncbridge</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>LSMinimumSystemVersion</key><string>11.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSRemovableVolumesUsageDescription</key><string>SyncBridge backs up and syncs your folders to external drives.</string>
  <key>NSNetworkVolumesUsageDescription</key><string>SyncBridge syncs folders on network drives you choose.</string>
  <key>NSDocumentsFolderUsageDescription</key><string>SyncBridge backs up and syncs the folders you choose.</string>
  <key>NSDesktopFolderUsageDescription</key><string>SyncBridge backs up and syncs the folders you choose.</string>
  <key>NSDownloadsFolderUsageDescription</key><string>SyncBridge backs up and syncs the folders you choose.</string>
</dict>
</plist>
PLIST

codesign --force --deep --sign - "$APP"

# Disk image: the app, a shortcut to Applications, and the uninstaller.
STAGE="$DIST/dmg-stage"
DMG="$DIST/SyncBridge-$VERSION-macos-${RID#osx-}.dmg"
rm -rf "$STAGE" "$DMG" && mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/"
ln -s /Applications "$STAGE/Applications"
cp "$ROOT/build/mac/Uninstall SyncBridge.command" "$STAGE/"
chmod +x "$STAGE/Uninstall SyncBridge.command"
if diskutil image create from -h >/dev/null 2>&1; then
  # macOS 26 and later; hdiutil still works there but is deprecated.
  diskutil image create from --format UDZO --volumeName "SyncBridge" "$STAGE" "$DMG" >/dev/null
else
  hdiutil create -volname "SyncBridge" -srcfolder "$STAGE" -ov -format UDZO "$DMG" >/dev/null
fi
rm -rf "$STAGE"
echo "Built $APP"
echo "Disk image $DMG"
