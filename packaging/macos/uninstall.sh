#!/bin/sh
set -eu
if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
PLIST=/Library/LaunchDaemons/de.bastion-rmm.agent.plist
# Merker: Der Dienst meldet sich beim Beenden in Bastion ab.
data="/Library/Application Support/BastionRMM"
if [ -d "$data" ]; then touch "$data/uninstalling" || true; fi
launchctl bootout system "$PLIST" 2>/dev/null || true
rm -f "$PLIST"
# Bastion Connect nur, wenn der Agent es angelegt hat und es nicht selbst installiert ist.
app="/Applications/Bastion Connect.app"
[ -f "$app/Contents/Resources/agent-version" ] && [ ! -f "/Library/Application Support/Bastion Connect/config.json" ] && rm -rf "$app"
rm -rf /var/run/bastion-agent /usr/local/bastion-agent
# Nur die Zugangsdaten bleiben, lesbar nur für root: Nach einer Neuinstallation bekommt das Gerät damit seinen Eintrag in Bastion zurück.
if [ -d "$data" ]; then
    if [ -f "$data/state.json" ]; then mv -f "$data/state.json" "$data/previous.json"; fi
    find "$data" -mindepth 1 -maxdepth 1 ! -name previous.json -exec rm -rf {} +
    rmdir "$data" 2>/dev/null || true
fi
echo "Bastion Agent entfernt."
