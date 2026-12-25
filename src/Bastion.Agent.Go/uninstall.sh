#!/bin/sh
# Entfernt den kleinen Bastion-Agent restlos: Dienst, Programm, Daten und Logs. Für OPNsense, pfSense, FreeBSD, OpenWrt, NAS und Linux ohne systemd.
# Aufruf als root: sh uninstall.sh [--yes] [--dir ORDNER]     --yes = ohne Rückfrage, --dir = nur, wenn er in einem eigenen Ordner liegt
# Ende mit 0 = alles weg oder nie da gewesen, 1 = etwas ist geblieben (steht in der Ausgabe), 2 = nicht ausgeführt.

# Der Agent weiß selbst, was er auf diesem System angelegt hat. Hier wird er nur gesucht.
find_agent() {
    volume=$(/sbin/getcfg SHARE_DEF defVolMP -f /etc/config/def_share.info 2>/dev/null)
    for folder in "$dir" /usr/local/bastion-agent /opt/bastion-agent "$volume/.qpkg/BastionAgent" /mnt/*/.bastion-agent /boot/config/plugins/bastion-agent; do
        [ -n "$folder" ] && [ -f "$folder/bastion-agent" ] || continue
        if [ "$folder" = /boot/config/plugins/bastion-agent ]; then
            # Vom USB-Stick eines Unraid startet nichts, der Agent läuft sonst aus dem Arbeitsspeicher.
            mkdir -p /usr/local/bastion-agent && cp "$folder/bastion-agent" /usr/local/bastion-agent/ && chmod 755 /usr/local/bastion-agent/bastion-agent || continue
            folder=/usr/local/bastion-agent
        fi
        if "$folder/bastion-agent" version > /dev/null 2>&1 < /dev/null; then program=$folder/bastion-agent; return 0; fi
        broken=$folder/bastion-agent
    done
    return 1
}

main() {
    yes='' dir='' program='' broken=''
    while [ $# -gt 0 ]; do
        case "$1" in
            --yes|-y) yes=--yes ;;
            --dir) dir=$2; [ $# -lt 2 ] || shift ;;
            *) echo "Unbekannte Angabe: $1" >&2; exit 2 ;;
        esac
        shift
    done
    [ "$(id -u)" -eq 0 ] || { echo "Bitte als root ausführen." >&2; exit 2; }
    if ! find_agent; then
        [ -n "$broken" ] || { echo "Auf diesem Gerät ist kein Bastion-Agent installiert."; exit 0; }
        echo "Das Programm $broken startet nicht mehr. Installiere den Agent mit --force neu und entferne ihn danach." >&2
        exit 1
    fi
    "$program" uninstall $yes
}

# Erst jetzt loslegen: Bricht der Download ab, passiert nichts.
main "$@"
