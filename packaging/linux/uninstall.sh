#!/bin/sh
set -eu
if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
# Merker: Der Dienst meldet sich beim Beenden in Bastion ab.
if [ -d /var/lib/bastion-agent ]; then touch /var/lib/bastion-agent/uninstalling || true; fi
systemctl disable --now bastion-agent 2>/dev/null || true
rm -f /etc/systemd/system/bastion-agent.service
systemctl daemon-reload
rm -f /usr/share/applications/bastion-agent-connect.desktop /usr/share/applications/bastion-agent-window.desktop
rm -rf /opt/bastion-agent
# Nur die Zugangsdaten bleiben, lesbar nur für root: Nach einer Neuinstallation bekommt das Gerät damit seinen Eintrag in Bastion zurück.
data=/var/lib/bastion-agent
if [ -d "$data" ]; then
    if [ -f "$data/state.json" ]; then mv -f "$data/state.json" "$data/previous.json"; fi
    find "$data" -mindepth 1 -maxdepth 1 ! -name previous.json -exec rm -rf {} +
    rmdir "$data" 2>/dev/null || true
fi
echo "Bastion Agent entfernt."
