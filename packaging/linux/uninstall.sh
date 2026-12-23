#!/bin/sh
set -eu
if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
systemctl disable --now bastion-agent 2>/dev/null || true
rm -f /etc/systemd/system/bastion-agent.service
systemctl daemon-reload
rm -f /usr/share/applications/bastion-agent-connect.desktop /usr/share/applications/bastion-agent-window.desktop
rm -rf /opt/bastion-agent /var/lib/bastion-agent
echo "Bastion Agent entfernt."
