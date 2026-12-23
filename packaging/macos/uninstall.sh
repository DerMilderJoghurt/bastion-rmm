#!/bin/sh
set -eu
if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
PLIST=/Library/LaunchDaemons/de.bastion-rmm.agent.plist
launchctl bootout system "$PLIST" 2>/dev/null || true
rm -f "$PLIST"
# Bastion Connect nur, wenn der Agent es angelegt hat und es nicht selbst installiert ist.
app="/Applications/Bastion Connect.app"
[ -f "$app/Contents/Resources/agent-version" ] && [ ! -f "/Library/Application Support/Bastion Connect/config.json" ] && rm -rf "$app"
rm -rf /var/run/bastion-agent /usr/local/bastion-agent "/Library/Application Support/BastionRMM"
echo "Bastion Agent entfernt."
