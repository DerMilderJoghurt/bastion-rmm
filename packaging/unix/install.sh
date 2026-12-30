#!/bin/sh
# Installiert den Bastion Agent als Dienst, unter Linux (systemd) und auf dem Mac (launchd).
# Aufruf: sudo ./install.sh https://rmm.example.de ENROLLMENT_TOKEN [ZERTIFIKAT_FINGERABDRUCK] [--force]
# Den Fingerabdruck nur angeben, wenn der Server ein selbstsigniertes Zertifikat nutzt.
# Ist der Agent schon für diesen Server eingerichtet, bleibt er unverändert. --force installiert ihn trotzdem neu.
#
# Ende mit: 0 = Agent läuft, 1 = falscher Aufruf oder unerwarteter Fehler, 2 = keine Administratorrechte,
# 3 = Gerät nicht unterstützt, 4 = Server nicht erreichbar, 5 = Token ungültig, abgelaufen oder aufgebraucht,
# 6 = Agent-Paket nicht geladen oder beschädigt, 7 = Installation gescheitert (ein vorhandener Agent läuft weiter),
# 8 = installiert, aber noch nicht mit dem Server verbunden.

# Der Server füllt diese Werte aus. Im Agent-Paket sind sie leer und kommen aus dem Aufruf.
server=''
token=''
thumbprint=''
source=''
# „Das ist mein Computer“: Der Agent trägt ihn nach der Anmeldung bei dem Benutzer ein, der den Befehl erzeugt hat.
own=''

fail() {
    code=$1; shift
    echo "Fehler $code: $*" >&2
    exit "$code"
}

settings() {
    system=$(uname -s)
    case "$system" in
        Linux)
            program=/opt/bastion-agent
            data=/var/lib/bastion-agent
            unit=/etc/systemd/system/bastion-agent.service ;;
        Darwin)
            program=/usr/local/bastion-agent
            data="/Library/Application Support/BastionRMM"
            unit=/Library/LaunchDaemons/de.bastion-rmm.agent.plist ;;
        *) fail 3 "$system wird nicht unterstützt." ;;
    esac
    exe="$program/bastion-agent"
}

# Welches Paket passt? Ein 32-Bit-System auf einem 64-Bit-Kern gibt es zum Beispiel auf dem Raspberry Pi.
check_device() {
    case "$(uname -m)" in
        x86_64|amd64) arch=x64 ;;
        aarch64|arm64) arch=arm64 ;;
        *) fail 3 "Der Agent braucht ein 64-Bit-System mit Intel-, AMD- oder ARM-Prozessor, dieses Gerät meldet $(uname -m)." ;;
    esac
    if [ "$(getconf LONG_BIT 2>/dev/null || echo 64)" = 32 ]; then fail 3 "Der Agent braucht ein 64-Bit-System, hier läuft ein 32-Bit-System."; fi
    if [ "$system" = Linux ] && ! command -v systemctl > /dev/null 2>&1; then fail 3 "Der Agent braucht systemd, das fehlt auf diesem Gerät."; fi
}

# ---- Dienst ----

service_running() {
    if [ "$system" = Linux ]; then systemctl is-active --quiet bastion-agent
    else launchctl print system/de.bastion-rmm.agent 2>/dev/null | grep -q 'state = running'; fi
}

# Startet den Dienst neu oder zum ersten Mal. Unter Linux macht systemd das in einem Schritt, der Dienst bleibt also auch dann
# nicht aus, wenn dieses Skript mittendrin endet.
restart_service() {
    if [ "$system" = Linux ]; then
        systemctl daemon-reload
        systemctl enable bastion-agent > /dev/null 2>&1
        systemctl reset-failed bastion-agent > /dev/null 2>&1
        systemctl restart bastion-agent || return 1
    else
        launchctl enable system/de.bastion-rmm.agent 2>/dev/null
        launchctl bootout system/de.bastion-rmm.agent 2>/dev/null
        # Der alte Dienst verschwindet erst nach einem Moment, so lange lehnt launchd den neuen ab.
        n=0
        until launchctl bootstrap system "$unit" 2>/dev/null; do
            n=$((n + 1)); [ "$n" -lt 30 ] || return 1
            sleep 1
        done
    fi
    # Ein Agent, der gleich wieder abstürzt, zählt nicht.
    sleep 3
    service_running
}

remove_service() {
    if [ "$system" = Linux ]; then
        # Den Zeitplan des Wächters legt der Agent selbst an.
        systemctl disable --now bastion-agent-guard.timer bastion-agent > /dev/null 2>&1
        rm -f "$unit" /etc/cron.d/bastion-agent /etc/systemd/system/bastion-agent-guard.timer /etc/systemd/system/bastion-agent-guard.service
        systemctl daemon-reload
    else
        launchctl bootout system/de.bastion-rmm.agent.guard 2>/dev/null
        launchctl bootout system/de.bastion-rmm.agent 2>/dev/null
        rm -f "$unit" /Library/LaunchDaemons/de.bastion-rmm.agent.guard.plist
    fi
}

# ---- Vorhandener Agent ----

# value DATEI NAME: ein Text aus einer JSON-Datei des Agents
value() { sed -n "s/.*\"$2\": *\"\([^\"]*\)\".*/\1/p" "$1" 2>/dev/null | head -n 1; }
address() { printf '%s' "$1" | tr '[:upper:]' '[:lower:]' | sed -e 's:/*$::' -e 's/^\(https:.*\):443$/\1/'; }
hex() { printf '%s' "$1" | tr '[:lower:]' '[:upper:]' | tr -cd '0-9A-F'; }

# Alle Adressen des Servers, die der Agent kennt, eine je Zeile
addresses() {
    value "$data/state.json" ServerUrl
    tr -d '\r\n' < "$data/state.json" 2>/dev/null | sed -n 's/.*"Addresses": *\[\([^]]*\)\].*/\1/p' | tr ',' '\n' | tr -d ' "'
    echo
}

# Angemeldet am selben Server? Vor der Anmeldung gibt es die Datei nicht.
same_server() {
    [ -s "$data/state.json" ] || return 1
    for known in $(addresses); do [ "$(address "$known")" = "$(address "$server")" ] && return 0; done
    return 1
}
same_certificate() { [ "$(hex "$(value "$data/config.json" ServerCertificateThumbprint)")" = "$(hex "$thumbprint")" ]; }

# forgotten: Der Kunde oder Standort des alten Agents wurde gelöscht. Mit seinen Zugangsdaten würde er sich gleich wieder deinstallieren.
forgotten() {
    same_server && command -v curl > /dev/null 2>&1 || return 1
    # Über die Standardeingabe, damit das Geheimnis nicht in der Prozessliste steht.
    answer=$(printf 'header = "X-Bastion-Agent-Id: %s"\nheader = "X-Bastion-Agent-Secret: %s"\n' "$(value "$data/state.json" AgentId)" "$(value "$data/state.json" AgentSecret)" |
        curl -sS --proxy-anyauth --connect-timeout 20 --max-time 60 -X POST -K - "$(printf '%s' "$server" | sed 's:/*$::')/api/agent/reinstall" 2>/dev/null) || return 1
    [ "$answer" != busy ] || fail 7 "Der bisherige Agent deinstalliert sich gerade. Bitte in ein paar Minuten noch einmal versuchen."
    [ "$answer" = removed ]
}

already_installed() {
    [ -x "$exe" ] && [ -e "$unit" ] && same_server && same_certificate || return 1
    if service_running; then echo "Der Bastion Agent ist schon installiert und läuft. Nichts zu tun."; return 0; fi
    echo "Der Bastion Agent ist schon installiert, läuft aber nicht. Er wird gestartet ..."
    if restart_service; then echo "Der Bastion Agent läuft wieder."; return 0; fi
    echo "Er startet nicht und wird deshalb neu installiert."
    return 1
}

# Beim Neustart des Dienstes enden auch die Shells von Bastion, und mit ihnen dieses Skript.
inside_agent() {
    if [ "$system" = Linux ]; then grep -q 'bastion-agent\.service' /proc/self/cgroup 2>/dev/null; return; fi
    p=$$
    while [ "${p:-0}" -gt 1 ]; do
        case "$(ps -o comm= -p "$p" 2>/dev/null)" in "$program"/*) return 0 ;; esac
        p=$(ps -o ppid= -p "$p" 2>/dev/null | tr -d ' ')
    done
    return 1
}

# ---- Paket vom Server ----

# sudo reicht die Proxy-Einstellungen meist nicht weiter.
system_proxy() {
    if [ "$system" = Darwin ]; then
        scutil --proxy 2>/dev/null | awk '$1 == "HTTPSEnable" { on = $3 } $1 == "HTTPSProxy" { host = $3 } $1 == "HTTPSPort" { port = $3 } END { if (on == 1 && host != "") print "http://" host (port ? ":" port : "") }'
    else
        sed -n 's/^\(export  *\)\{0,1\}[hH][tT][tT][pP][sS]_[pP][rR][oO][xX][yY]=//p' /etc/environment 2>/dev/null | tail -n 1 | tr -d "\"'"
    fi
}

# download ADRESSE ZIEL: mehrere Versuche, zuerst wie eingestellt, danach auch über den Proxy des Systems. Der letzte HTTP-Code steht in $status.
download() {
    for wait in 5 15 30 60 0; do
        if status=$(curl -sSL --proxy-anyauth --connect-timeout 20 --speed-limit 100 --speed-time 60 -o "$2" -w '%{http_code}' "$1" 2> "$work/error") && [ "$status" = 200 ]; then return 0; fi
        reason=$(tail -n 1 "$work/error")
        [ -n "$reason" ] || reason="Der Server antwortet mit $status."
        case "$status" in
            400|401|403|404|410) return 1 ;;
            000|'') if [ -z "${https_proxy:-}${HTTPS_PROXY:-}" ]; then https_proxy=$(system_proxy); if [ -n "$https_proxy" ]; then export https_proxy; else unset https_proxy; fi; fi ;;
        esac
        [ "$wait" = 0 ] && return 1
        echo "$reason Neuer Versuch in $wait Sekunden ..."
        sleep "$wait"
    done
}

fetch() {
    command -v curl > /dev/null 2>&1 || fail 6 "Das Programm curl fehlt."
    if ! download "$source.list" "$work/list"; then
        [ "$status" != 404 ] || fail 5 "Der Server kennt das Installations-Token nicht (mehr). Bitte in Bastion ein neues erzeugen."
        fail 4 "Der Server ist nicht erreichbar. $reason"
    fi
    case "$(head -n 1 "$work/list" | tr -d '\r')" in
        active) ;;
        expired) fail 5 "Das Installations-Token ist abgelaufen. Bitte in Bastion ein neues erzeugen." ;;
        revoked) fail 5 "Das Installations-Token wurde widerrufen. Bitte in Bastion ein neues erzeugen." ;;
        exhausted) fail 5 "Mit dem Installations-Token sind schon so viele Geräte angemeldet, wie es erlaubt. Bitte in Bastion ein neues erzeugen." ;;
        *) fail 4 "Unter der Adresse antwortet nicht Bastion, sondern vermutlich ein Proxy oder eine Anmeldeseite." ;;
    esac
    url=$(awk -v arch="$arch" '$1 == arch { print $2 }' "$work/list")
    sum=$(awk -v arch="$arch" '$1 == arch { print tolower($3) }' "$work/list" | tr -d '\r')
    [ -n "$url" ] || fail 3 "Für $arch liegt kein Agent-Paket auf dem Server."
    echo "Lade den Agent ($arch) ..."
    download "$url" "$work/agent.tar.gz" || fail 6 "Das Agent-Paket ließ sich nicht laden. $reason"
    if command -v sha256sum > /dev/null 2>&1; then actual=$(sha256sum "$work/agent.tar.gz"); else actual=$(shasum -a 256 "$work/agent.tar.gz"); fi
    [ "${actual%% *}" = "$sum" ] || fail 6 "Die Prüfsumme des Agent-Pakets stimmt nicht."
    files="$work/agent"
    { mkdir "$files" && tar -xzf "$work/agent.tar.gz" -C "$files"; } || fail 6 "Das Agent-Paket ließ sich nicht entpacken."
}

# ---- Tauschen und zurücknehmen ----

each_file() { printf '%s\n' "$program/appsettings.json" "$data/config.json" "$data/state.json" "$unit"; }

backup() {
    n=0
    each_file | while IFS= read -r file; do
        n=$((n + 1))
        [ ! -f "$file" ] || cp -p "$file" "$work/backup-$n" || exit 1
    done && { [ ! -f "$exe" ] || cp -p "$exe" "$exe.setup-old"; }
}

restore() {
    n=0
    each_file | while IFS= read -r file; do
        n=$((n + 1))
        if [ -f "$work/backup-$n" ]; then cp -p "$work/backup-$n" "$file"; else rm -f "$file"; fi
    done
    [ ! -f "$exe.setup-old" ] || mv -f "$exe.setup-old" "$exe"
}

# Läuft bei jedem Ende. Ohne bestätigte Installation kommt der vorherige Stand zurück.
cleanup() {
    result=$?
    trap - EXIT
    trap '' HUP INT TERM
    if [ "$swapped" = 1 ]; then
        if [ "$existed" = 1 ]; then
            echo "Der vorherige Agent kommt zurück ..." >&2
            restore
            if restart_service; then echo "Der vorherige Agent läuft wieder." >&2; else echo "Der vorherige Agent startet nicht." >&2; fi
        else
            remove_service
            rm -rf "$program" "$data"
        fi
    fi
    rm -f "$program/bastion-agent.setup-new" "$exe.setup-old"
    rmdir "$program" 2>/dev/null
    [ -z "$work" ] || rm -rf "$work"
    exit "$result"
}

write_config() {
    (umask 077; printf '{ "Bastion": { "ServerUrl": "%s", "EnrollmentToken": "%s", "ServerCertificateThumbprint": "%s"%s } }\n' "$server" "$token" "$thumbprint" "${own:+, \"OwnComputer\": true}" > "$data/config.json")
}

install_files() {
    existed=1
    # Ohne Dienst sind das Reste einer früheren Deinstallation.
    if [ ! -e "$unit" ]; then
        existed=0
        rm -rf "$program" "$data"
        [ "$system" = Linux ] || rm -rf /Library/Logs/BastionRMM
    fi

    # Alles, was schiefgehen kann, passiert neben dem laufenden Agent: kopieren, prüfen, probeweise starten.
    new="$program/bastion-agent.setup-new"
    { mkdir -p "$program" && chmod 755 "$program" && cp "$files/bastion-agent" "$new" && chmod 755 "$new"; } || fail 7 "Der Agent ließ sich nicht nach $program kopieren."
    # Ohne Apple-Signatur blockiert macOS geladene Programme, solange sie dieses Merkmal tragen.
    [ "$system" = Linux ] || xattr -d com.apple.quarantine "$new" 2>/dev/null
    version=$("$new" version < /dev/null 2> "$work/error") && [ -n "$version" ] || fail 7 "Das Programm startet auf diesem Gerät nicht. $(tail -n 1 "$work/error")"

    { mkdir -p "$data" && chmod 700 "$data" && backup; } || fail 7 "Der vorhandene Agent ließ sich nicht sichern."
    moving=0
    if [ -s "$data/state.json" ] && { [ "$fresh" = 1 ] || ! same_server; }; then moving=1; fi
    swapped=1
    if [ -f "$files/appsettings.json" ]; then cp "$files/appsettings.json" "$program/appsettings.json" && chmod 644 "$program/appsettings.json" || fail 7 "Die Einstellungen ließen sich nicht schreiben."; fi
    write_config || fail 7 "Die Einstellungen ließen sich nicht schreiben."
    # Zugangsdaten eines anderen Servers gelten hier nicht. Ohne sie meldet sich der Agent neu an.
    [ "$moving" = 0 ] || rm -f "$data/state.json"
    [ "$system" = Linux ] || mkdir -p /Library/Logs/BastionRMM
    # Ein früher abgelehntes Token steht noch im Log und zählt nicht.
    seen=$(cat "$data"/log/agent-*.log 2>/dev/null | wc -l)
    { cp "$files/$(basename "$unit")" "$unit" && chmod 644 "$unit" && chown 0:0 "$unit" && mv -f "$new" "$exe"; } || fail 7 "Der Dienst ließ sich nicht einrichten."
    restart_service || fail 7 "Der Dienst startet nicht."
}

# Eine zweite Verbindung mit den Zugangsdaten des Agents zeigt, ob der Server ihn wirklich annimmt.
wait_for_server() {
    echo "Warte auf die Verbindung zum Server ..."
    until=$(($(date +%s) + 120))
    while :; do
        if [ -s "$data/state.json" ]; then
            answer=$("$exe" trial-connection < /dev/null 2>/dev/null | grep '^trial:' | tail -n 1)
            if [ "$answer" = trial:ok ]; then return 0; fi
            problem=${answer#trial:error }
        else
            problem=$(cat "$data"/log/agent-*.log 2>/dev/null | tail -n "+$((seen + 1))" | sed -n 's/.*Verbindung fehlgeschlagen: //p' | tail -n 1)
            case "$problem" in *Enrollment-Token*abgelehnt*) return 5 ;; esac
        fi
        [ "$(date +%s)" -lt "$until" ] || return 8
        sleep 3
    done
}

main() {
    force=0; swapped=0; existed=0; work=''; files=''; position=0
    for argument in "$@"; do
        case "$argument" in
            --force) force=1 ;;
            -*) fail 1 "Unbekannte Option $argument." ;;
            *) position=$((position + 1)); case "$position" in 1) server=$argument ;; 2) token=$argument ;; 3) thumbprint=$argument ;; esac ;;
        esac
    done
    [ "$(id -u)" -eq 0 ] || fail 2 "Bitte mit sudo ausführen."
    if [ -z "$server" ] || [ -z "$token" ]; then fail 1 "Aufruf: sudo ./install.sh <Server-Adresse> <Token> [Fingerabdruck] [--force]"; fi
    settings
    check_device
    fresh=0
    if forgotten; then fresh=1; echo "Der bisherige Eintrag dieses Geräts ist in Bastion gelöscht. Der Agent wird neu angemeldet."; fi
    if [ "$force" = 0 ] && [ "$fresh" = 0 ] && already_installed; then
        [ -z "$own" ] || echo "Zu deinen Computern fügst du ihn in Bastion hinzu: oben rechts dein Profil, „Bastion Connect“, „Diesen Computer hinzufügen“."
        exit 0
    fi
    if inside_agent; then fail 7 "Aus der Shell von Bastion heraus geht das nicht, sie endet mit dem Agent. Bitte direkt am Gerät oder per SSH ausführen."; fi

    trap cleanup EXIT
    trap 'exit 1' HUP INT TERM
    work=$(mktemp -d) || fail 7 "Es lässt sich kein Ordner für die Installation anlegen."
    if [ -n "$source" ]; then fetch; else files=$(cd "$(dirname "$0")" && pwd); fi
    [ -f "$files/bastion-agent" ] || fail 6 "Das Programm bastion-agent fehlt neben diesem Skript."
    install_files
    wait_for_server; result=$?
    # Beim Wechsel zu einem anderen Server bleibt der Agent sonst ganz ohne Verbindung.
    if [ "$result" = 0 ] || [ "$moving" = 0 ]; then swapped=0; fi
    case "$result" in
        0) echo "Fertig. Der Bastion Agent $version ist mit $server verbunden." ;;
        5) fail 5 "Der Server hat das Installations-Token abgelehnt. Bitte in Bastion ein neues erzeugen." ;;
        *) fail 8 "Der Agent $version hat sich in zwei Minuten nicht mit $server verbunden.${problem:+ $problem} Log: $data/log" ;;
    esac
}

# Erst jetzt loslegen: Bricht der Download ab, passiert nichts.
main "$@"
