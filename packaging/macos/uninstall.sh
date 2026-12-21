#!/bin/sh
set -eu
if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
PLIST=/Library/LaunchDaemons/de.bastion-rmm.agent.plist
launchctl bootout system "$PLIST" 2>/dev/null || true
rm -f "$PLIST"
rm -rf /usr/local/bastion-agent "/Library/Application Support/BastionRMM"
echo "Bastion Agent entfernt."
