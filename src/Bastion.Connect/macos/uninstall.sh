#!/bin/sh
set -eu
[ "$(id -u)" = 0 ] || { echo "Bitte mit sudo ausführen." >&2; exit 1; }
app="/Applications/Bastion Connect.app"
launchctl bootout system/rmm.bastion.connect 2>/dev/null || true
rm -f /Library/LaunchDaemons/rmm.bastion.connect.plist
pkill -f "$app/Contents/MacOS/bastion-connect" 2>/dev/null || true
rm -rf "$app" "/Library/Application Support/Bastion Connect"
echo "Bastion Connect wurde entfernt."
