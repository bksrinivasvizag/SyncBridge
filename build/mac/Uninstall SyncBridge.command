#!/bin/sh
# Removes SyncBridge from this Mac. Double-click it in Finder (it opens in Terminal).
# Your synced files, their .syncdata history folders and your rclone cloud accounts are not touched.

APP="/Applications/SyncBridge.app"
AGENT="$HOME/Library/LaunchAgents/com.syncbridge.app.plist"
DATA="$HOME/Library/Application Support/SyncBridge"

echo "Uninstalling SyncBridge..."

# Quit the app if it is running.
osascript -e 'tell application "SyncBridge" to quit' >/dev/null 2>&1
sleep 2
pkill -f "SyncBridge.app/Contents/MacOS/SyncBridge" >/dev/null 2>&1

# Stop starting at sign-in.
if [ -f "$AGENT" ]; then
  launchctl unload "$AGENT" >/dev/null 2>&1
  rm -f "$AGENT"
  echo "Removed start at sign-in."
fi

# Move the app to the Trash (so it can still be recovered).
if [ -d "$APP" ]; then
  osascript -e "tell application \"Finder\" to delete POSIX file \"$APP\"" >/dev/null 2>&1 || rm -rf "$APP"
  echo "Moved SyncBridge.app to the Trash."
else
  echo "SyncBridge.app is not in /Applications (if you put it elsewhere, drag it to the Trash yourself)."
fi

# Ask about jobs, settings and logs. Deleting them first saves a copy of the jobs in Documents,
# where a new installation finds it and offers to restore it.
if [ -d "$DATA" ]; then
  printf "Also delete your SyncBridge jobs, settings and logs? (your jobs are backed up first) [y/N] "
  read answer
  case "$answer" in
    [yY]*)
      BACKUPS="$HOME/Documents/SyncBridge Backups"
      if [ -f "$DATA/jobs.json" ]; then
        if mkdir -p "$BACKUPS" && cp "$DATA/jobs.json" "$BACKUPS/SyncBridge-jobs-before-uninstall-$(date +%Y-%m-%d_%H%M%S).json"; then
          echo "Saved a copy of your jobs in $BACKUPS"
        else
          echo "Could not back up the jobs, so nothing was deleted: $DATA"
          exit 1
        fi
      fi
      rm -rf "$DATA"; echo "Deleted $DATA" ;;
    *) echo "Kept $DATA (a later reinstall picks up where you left off)." ;;
  esac
fi

echo "Done. You can close this window."
