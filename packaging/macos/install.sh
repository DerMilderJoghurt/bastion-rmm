#!/bin/sh
# Installiert den Bastion Agent als launchd-Daemon.
# Aufruf: sudo ./install.sh https://rmm.example.de ENROLLMENT_TOKEN [ZERTIFIKAT_FINGERABDRUCK]
# Den Fingerabdruck nur angeben, wenn der Server ein selbstsigniertes Zertifikat nutzt.
set -eu

if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 1; fi
if [ $# -lt 2 ]; then echo "Aufruf: sudo $0 <ServerUrl> <EnrollmentToken> [Fingerabdruck]" >&2; exit 1; fi

SERVER_URL="$1"
TOKEN="$2"
THUMBPRINT="${3:-}"
SRC_DIR="$(cd "$(dirname "$0")" && pwd)"
INSTALL_DIR=/usr/local/bastion-agent
DATA_DIR="/Library/Application Support/BastionRMM"
PLIST=/Library/LaunchDaemons/de.bastion-rmm.agent.plist

# Ohne Dienst sind das Reste einer früheren Deinstallation.
if [ ! -e "$PLIST" ]; then rm -rf "$INSTALL_DIR" "$DATA_DIR" /Library/Logs/BastionRMM; fi
rm -f "$DATA_DIR/previous.json"

launchctl bootout system "$PLIST" 2>/dev/null || true

mkdir -p "$INSTALL_DIR" /Library/Logs/BastionRMM
install -m 0755 "$SRC_DIR/bastion-agent" "$INSTALL_DIR/bastion-agent"
[ -f "$SRC_DIR/appsettings.json" ] && install -m 0644 "$SRC_DIR/appsettings.json" "$INSTALL_DIR/appsettings.json"
# Unsigniertes Binary: Quarantäne-Attribut entfernen (Signatur/Notarisierung folgt später).
xattr -d com.apple.quarantine "$INSTALL_DIR/bastion-agent" 2>/dev/null || true

mkdir -p "$DATA_DIR"
chmod 700 "$DATA_DIR"
umask 077
cat > "$DATA_DIR/config.json" <<JSON
{ "Bastion": { "ServerUrl": "$SERVER_URL", "EnrollmentToken": "$TOKEN", "ServerCertificateThumbprint": "$THUMBPRINT" } }
JSON

install -m 0644 "$SRC_DIR/de.bastion-rmm.agent.plist" "$PLIST"
chown root:wheel "$PLIST"
launchctl bootstrap system "$PLIST"
echo "Bastion Agent installiert. Log: /Library/Logs/BastionRMM/agent.log"
