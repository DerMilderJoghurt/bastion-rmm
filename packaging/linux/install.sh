#!/bin/sh
# Installiert den Bastion Agent als systemd-Dienst.
# Aufruf: sudo ./install.sh https://rmm.example.de ENROLLMENT_TOKEN [ZERTIFIKAT_FINGERABDRUCK]
# Den Fingerabdruck nur angeben, wenn der Server ein selbstsigniertes Zertifikat nutzt.
set -eu

if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
if [ $# -lt 2 ]; then echo "Aufruf: sudo $0 <ServerUrl> <EnrollmentToken> [Fingerabdruck]" >&2; exit 1; fi

SERVER_URL="$1"
TOKEN="$2"
THUMBPRINT="${3:-}"
SRC_DIR="$(cd "$(dirname "$0")" && pwd)"
INSTALL_DIR=/opt/bastion-agent
DATA_DIR=/var/lib/bastion-agent

# Ohne Dienst sind das Reste einer früheren Deinstallation.
if [ ! -e /etc/systemd/system/bastion-agent.service ]; then rm -rf "$INSTALL_DIR" "$DATA_DIR"; fi
rm -f "$DATA_DIR/previous.json"

install -d -m 0755 "$INSTALL_DIR"
install -m 0755 "$SRC_DIR/bastion-agent" "$INSTALL_DIR/bastion-agent"
[ -f "$SRC_DIR/appsettings.json" ] && install -m 0644 "$SRC_DIR/appsettings.json" "$INSTALL_DIR/appsettings.json"

install -d -m 0700 "$DATA_DIR"
umask 077
cat > "$DATA_DIR/config.json" <<JSON
{ "Bastion": { "ServerUrl": "$SERVER_URL", "EnrollmentToken": "$TOKEN", "ServerCertificateThumbprint": "$THUMBPRINT" } }
JSON

install -m 0644 "$SRC_DIR/bastion-agent.service" /etc/systemd/system/bastion-agent.service
systemctl daemon-reload
systemctl enable --now bastion-agent
echo "Bastion Agent installiert. Status: systemctl status bastion-agent"
