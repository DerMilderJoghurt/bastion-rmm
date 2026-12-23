#!/bin/sh
# Bastion Connect für Debian und Ubuntu. Bastion trägt beim Abruf Adresse und Schlüssel ein. Aufruf: siehe Bastion, Benutzermenü, „Bastion Connect“.
# Entfernen: sudo apt remove bastion-connect
set -eu
[ "$(id -u)" = 0 ] || { echo "Bitte mit sudo ausführen." >&2; exit 1; }
command -v apt-get >/dev/null && command -v dpkg >/dev/null || { echo "Dieses Skript ist für Debian und Ubuntu." >&2; exit 1; }
arch=$(dpkg --print-architecture)
case "$arch" in amd64|arm64) ;; *) echo "Nicht unterstützte Architektur: $arch" >&2; exit 1 ;; esac

work=$(mktemp -d); trap 'rm -rf "$work"' EXIT
chmod 755 "$work" # apt liest das Paket als eigener Benutzer
echo "Bastion Connect wird geladen ($arch) …"
curl -fsSL @CURL@ -o "$work/bastion-connect.deb" "@URL@/linux-$arch.deb"
echo "Bastion Connect wird installiert …"
# Eine frühere Version wird ersetzt, offene Verbindungen enden dabei. Eingetragene Server bleiben.
# Ohne </dev/null läse apt den Rest dieses Skripts als Eingabe.
DEBIAN_FRONTEND=noninteractive apt-get install -y -q --reinstall --allow-downgrades "$work/bastion-connect.deb" </dev/null
echo "Fertig. Klicke in Bastion am Gerät auf den gewünschten Punkt im Menü „VPN“."
