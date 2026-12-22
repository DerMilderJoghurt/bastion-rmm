#!/bin/sh
# Bastion Connect für macOS. Bastion trägt beim Abruf Adresse und Schlüssel ein. Aufruf: siehe Bastion, Menü „VPN“.
# Entfernen: sudo "/Applications/Bastion Connect.app/Contents/Resources/uninstall.sh"
set -eu
[ "$(uname -s)" = Darwin ] || { echo "Dieses Skript ist für macOS." >&2; exit 1; }
[ "$(id -u)" = 0 ] || { echo "Bitte mit sudo ausführen." >&2; exit 1; }
# Unter Rosetta meldet uname „x86_64“, obwohl ein Apple-Chip arbeitet.
if [ "$(sysctl -n hw.optional.arm64 2>/dev/null || echo 0)" = 1 ]; then arch=arm64; else arch=amd64; fi

work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
echo "Bastion Connect wird geladen ($arch) …"
curl -fsSL @CURL@ -o "$work/app.tar.gz" "@URL@/macos-$arch.tar.gz"
tar -xzf "$work/app.tar.gz" -C "$work"

app="/Applications/Bastion Connect.app"
daemon=/Library/LaunchDaemons/rmm.bastion.connect.plist
echo "Bastion Connect wird installiert …"
# Eine frühere Version wird ersetzt, offene Verbindungen enden dabei. Eingetragene Server bleiben.
launchctl bootout system/rmm.bastion.connect 2>/dev/null || true
pkill -f "$app/Contents/MacOS/bastion-connect" 2>/dev/null || true
rm -rf "$app"
cp -R "$work/Bastion Connect.app" "$app"
chown -R root:wheel "$app"
"$app/Contents/MacOS/bastion-connect" add-server "$app/Contents/Resources/server.json"
cp "$app/Contents/Resources/rmm.bastion.connect.plist" "$daemon"
chown root:wheel "$daemon"; chmod 644 "$daemon"
launchctl bootstrap system "$daemon"
/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister -f "$app" || true
echo "Fertig. Klicke in Bastion noch einmal auf den gewünschten Punkt im Menü „VPN“."
