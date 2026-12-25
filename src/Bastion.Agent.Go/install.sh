#!/bin/sh
# Installiert den kleinen Bastion-Agent auf OPNsense, pfSense, FreeBSD, OpenWrt, NAS und Linux ohne systemd.
# Aufruf als root: sh install.sh [--force] [--dir ORDNER]
# Ist der Agent schon für diesen Server eingerichtet, bleibt er unverändert. --force installiert ihn trotzdem neu.
#
# Ende mit: 0 = Agent läuft, 1 = falscher Aufruf oder unerwarteter Fehler, 2 = nicht als root,
# 3 = Gerät nicht unterstützt, 4 = Server nicht erreichbar, 5 = Token ungültig, abgelaufen oder aufgebraucht,
# 6 = Agent-Paket nicht geladen oder beschädigt, 7 = Installation gescheitert (ein vorhandener Agent läuft weiter),
# 8 = installiert, aber noch nicht mit dem Server verbunden.

# Der Server füllt diese Werte aus.
server=''
token=''
thumbprint=''
source=''

fail() {
    code=$1; shift
    echo "Fehler $code: $*" >&2
    exit "$code"
}

# Welches Paket passt? Es braucht keine Bibliotheken, deshalb zählt nur der Kern.
check_device() {
    case "$(uname -s)" in
        Linux) os=linux ;;
        FreeBSD) os=freebsd ;;
        *) fail 3 "$(uname -s) wird nicht unterstützt." ;;
    esac
    machine=$(uname -m)
    case "$machine" in
        x86_64|amd64) arch=x64 ;;
        i[3-6]86|x86) arch=x86 ;;
        aarch64|arm64) arch=arm64 ;;
        arm*) arch=arm ;;
        mips|mips64)
            # Der Kern nennt beide Bytefolgen gleich, die Programme verraten sie im sechsten Byte.
            arch=$machine
            if [ "$(dd if=/bin/sh bs=1 skip=5 count=1 2>/dev/null | tr '\001' l)" = l ]; then arch=${machine}le; fi ;;
        mipsel) arch=mipsle ;;
        mips64el) arch=mips64le ;;
        riscv64) arch=riscv64 ;;
        *) fail 3 "Für diesen Prozessor ($machine) gibt es keinen Agent." ;;
    esac
    rid=go-$os-$arch
}

# load ADRESSE ZIEL: mit dem Programm, das es hier gibt.
load() {
    if command -v curl > /dev/null 2>&1; then curl -fsSL --connect-timeout 20 --speed-limit 100 --speed-time 60 -o "$2" "$1" 2> "$work/error"
    elif command -v fetch > /dev/null 2>&1; then fetch -q -T 60 -o "$2" "$1" 2> "$work/error"
    elif command -v wget > /dev/null 2>&1; then wget -q -T 60 -O "$2" "$1" 2> "$work/error"
    elif command -v uclient-fetch > /dev/null 2>&1; then uclient-fetch -q -T 60 -O "$2" "$1" 2> "$work/error"
    else fail 6 "Zum Herunterladen fehlt curl, fetch oder wget."; fi
}

download() {
    for wait in 5 15 30 0; do
        if load "$1" "$2" && [ -s "$2" ]; then return 0; fi
        reason=$(tail -n 1 "$work/error" 2>/dev/null)
        # Diese Antworten ändern sich beim nächsten Versuch nicht.
        case "$reason" in *40[0134]*|*410*|*"Not Found"*|*Forbidden*) return 1 ;; esac
        [ "$wait" != 0 ] || return 1
        echo "${reason:-Der Server antwortet nicht.} Neuer Versuch in $wait Sekunden ..."
        sleep "$wait"
    done
}

checksum() {
    if command -v sha256sum > /dev/null 2>&1; then sha256sum < "$1"
    elif command -v sha256 > /dev/null 2>&1; then sha256 -q < "$1"
    elif command -v shasum > /dev/null 2>&1; then shasum -a 256 < "$1"
    elif command -v openssl > /dev/null 2>&1; then openssl dgst -sha256 < "$1" | sed 's/.*= *//'
    else fail 6 "Zum Prüfen des Pakets fehlt sha256sum, sha256 oder openssl."; fi
}

fetch_agent() {
    if ! download "$source.list" "$work/list"; then
        case "$reason" in *404*|*"Not Found"*) fail 5 "Der Server kennt das Installations-Token nicht (mehr). Bitte in Bastion ein neues erzeugen." ;; esac
        fail 4 "Der Server ist nicht erreichbar. $reason"
    fi
    case "$(head -n 1 "$work/list" | tr -d '\r')" in
        active) ;;
        expired) fail 5 "Das Installations-Token ist abgelaufen. Bitte in Bastion ein neues erzeugen." ;;
        revoked) fail 5 "Das Installations-Token wurde widerrufen. Bitte in Bastion ein neues erzeugen." ;;
        exhausted) fail 5 "Mit dem Installations-Token sind schon so viele Geräte angemeldet, wie es erlaubt. Bitte in Bastion ein neues erzeugen." ;;
        *) fail 4 "Unter der Adresse antwortet nicht Bastion, sondern vermutlich ein Proxy oder eine Anmeldeseite." ;;
    esac
    line=$(tr -d '\r' < "$work/list" | grep "^$rid ") || fail 3 "Für dieses Gerät ($rid) liegt kein Agent-Paket auf dem Server."
    url=${line#* }; sum=${url##* }; url=${url%% *}
    echo "Lade den Agent ($rid) ..."
    download "$url" "$work/agent.tar.gz" || fail 6 "Das Agent-Paket ließ sich nicht laden. $reason"
    actual=$(checksum "$work/agent.tar.gz") || exit 6
    [ "${actual%% *}" = "$sum" ] || fail 6 "Die Prüfsumme des Agent-Pakets stimmt nicht."
}

# Manche Systeme starten aus /tmp keine Programme, andere haben dort keinen Platz.
unpack() {
    for place in "$work" /var/tmp /root /usr/local /opt; do
        [ -d "$place" ] && [ -w "$place" ] || continue
        folder=$place
        [ "$place" = "$work" ] || { folder=$place/.bastion-setup-$$; mkdir -m 700 "$folder" 2>/dev/null || continue; extra=$folder; }
        if (cd "$folder" && gzip -dc "$work/agent.tar.gz" | tar -xf - bastion-agent) 2> "$work/error" && "$folder/bastion-agent" version > /dev/null 2> "$work/error" < /dev/null; then
            program=$folder/bastion-agent
            return 0
        fi
        rm -f "$folder/bastion-agent"
        [ -z "$extra" ] || { rmdir "$extra" 2>/dev/null; extra=''; }
    done
    fail 7 "Das Programm startet auf diesem Gerät nicht. $(tail -n 1 "$work/error")"
}

cleanup() {
    result=$?
    trap - EXIT
    rm -rf "$work"
    [ -z "$extra" ] || rm -rf "$extra"
    exit "$result"
}

main() {
    [ "$(id -u)" -eq 0 ] || fail 2 "Bitte als root ausführen."
    [ -n "$server" ] && [ -n "$token" ] && [ -n "$source" ] || fail 1 "Dieses Skript kommt fertig ausgefüllt aus Bastion. Von Hand geht es mit: bastion-agent install ADRESSE TOKEN"
    check_device
    work=''; extra=''
    trap cleanup EXIT
    trap 'exit 1' HUP INT TERM
    work=$(mktemp -d /tmp/bastion-setup.XXXXXX) || fail 7 "Es lässt sich kein Ordner für die Installation anlegen."
    fetch_agent
    unpack
    "$program" install "$@" "$server" "$token" "$thumbprint" < /dev/null
}

# Erst jetzt loslegen: Bricht der Download ab, passiert nichts.
main "$@"
