#!/bin/sh
# Installs (or updates) SyncBridge in /Applications from the disk image in dist/, keeping jobs and settings.
# Run on the Mac from the project folder:  sh build/mac/install-local.sh
set -e
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
DMG="$(ls -t "$ROOT"/dist/SyncBridge-*-macos-*.dmg | head -1)"
APP=/Applications/SyncBridge.app

[ -x "$APP/Contents/MacOS/SyncBridge" ] && "$APP/Contents/MacOS/SyncBridge" --quit || true
sleep 1
MNT=$(mktemp -d /tmp/sbdmg.XXXX)
hdiutil attach "$DMG" -nobrowse -readonly -mountpoint "$MNT" >/dev/null 2>&1
rm -rf "$APP"
ditto "$MNT/SyncBridge.app" "$APP"
hdiutil detach "$MNT" >/dev/null 2>&1 || true
rmdir "$MNT" 2>/dev/null || true
echo "Installed $(basename "$DMG") into $APP"
open "$APP"
