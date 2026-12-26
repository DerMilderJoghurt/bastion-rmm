#!/bin/bash
# Startet den Bastion-Agent als App unter Home Assistant OS. Beim ersten Mal holt sie ihn vom eigenen Bastion-Server, danach
# aktualisiert er sich wie auf jedem anderen Gerät selbst.
set -u

options=/data/options.json
folder=/data/bastion
program=/data/program/bastion-agent
umask 077

say() { echo "$(date '+%Y-%m-%d %H:%M:%S') $*" >&2; }
# Hier hilft nur, die Angaben zu ändern. Danach startet Home Assistant die App ohnehin neu.
stop() { say "FEHLER: $*"; exit 1; }

option() { jq -r --arg name "$1" '.[$name] // "" | tostring' "$options" | tr -d '\r\n' | sed 's/^[[:space:]]*//; s/[[:space:]]*$//'; }

server=$(option server)
token=$(option token)
fingerprint=$(option fingerprint | tr -cd '0-9A-Fa-f' | tr 'a-f' 'A-F')

case "$server" in
    '') stop "Die Server-Adresse fehlt. Du findest sie in Bastion unter „Agent installieren“, Home Assistant." ;;
    https://*) ;;
    http://*) stop "Die Server-Adresse muss mit https:// beginnen." ;;
    *://*) stop "Die Server-Adresse ist ungültig: $server" ;;
    *) server=https://$server ;;
esac
while [ "${server%/}" != "$server" ]; do server=${server%/}; done
case "$token" in
    '') stop "Das Installations-Token fehlt. Du findest es in Bastion unter „Agent installieren“, Home Assistant." ;;
    *[!A-Za-z0-9_-]*) stop "Das Installations-Token enthält Zeichen, die dort nicht vorkommen. Bitte noch einmal aus Bastion kopieren." ;;
esac
[ -z "$fingerprint" ] || [ "${#fingerprint}" -eq 64 ] || stop "Der Fingerabdruck muss 64 Zeichen haben (SHA-256)."

case "$(uname -m)" in
    x86_64) rid=go-linux-x64 ;;
    aarch64) rid=go-linux-arm64 ;;
    *) stop "Für diesen Prozessor ($(uname -m)) gibt es keinen Agent." ;;
esac

mkdir -p "$folder" /data/program
work=$(mktemp -d) || stop "Es ist kein Speicherplatz frei."
trap 'rm -rf "$work"' EXIT

pin=()
# Bei einem selbst signierten Zertifikat zählt der Fingerabdruck. Erst wenn er passt, geht das Token an den Server, und jede weitere
# Verbindung muss denselben Schlüssel vorweisen.
check_certificate() {
    [ -n "$fingerprint" ] && [ "${#pin[@]}" -eq 0 ] || return 0
    curl -sS --proto '=https' --insecure --connect-timeout 20 --max-time 60 -o /dev/null -w '%{certs}' "$server/" 2> "$work/error" \
        | sed '/-----END CERTIFICATE-----/q' | openssl x509 -out "$work/server.pem" 2> /dev/null || return 1
    [ "$(openssl x509 -in "$work/server.pem" -outform der | sha256sum | cut -d ' ' -f 1 | tr 'a-f' 'A-F')" = "$fingerprint" ] || return 2
    pin=(--insecure --pinnedpubkey "sha256//$(openssl x509 -in "$work/server.pem" -noout -pubkey | openssl pkey -pubin -outform der | openssl dgst -sha256 -binary | base64)")
}

# load ADRESSE ZIEL [KOPFZEILEN]: setzt status auf den HTTP-Code, 000 = nicht erreichbar.
load() {
    : > "$work/error"
    status=000
    check_certificate
    case $? in 1) return ;; 2) status=certificate; return ;; esac
    status=$(curl -sSL --proto '=https' --connect-timeout 20 --speed-limit 100 --speed-time 60 "${pin[@]}" ${3:+-H "@$3"} -o "$2" -w '%{http_code}' "$1" 2> "$work/error")
    [ -n "$status" ] || status=000
}

reason() { grep -m 1 '^curl: ' "$work/error" | sed 's/^curl: ([0-9]*) //'; }

# Der Agent ist brauchbar, wenn er startet. Nach dem Einspielen einer Sicherung auf einem anderen Gerät passt er womöglich nicht mehr.
usable() { [ -x "$program" ] && "$program" version > /dev/null 2>&1; }

unpack() {
    rm -rf "$work/new" && mkdir "$work/new" && tar -xzf "$work/agent.tar.gz" -C "$work/new" bastion-agent 2> /dev/null || return 1
    chmod 0755 "$work/new/bastion-agent" && "$work/new/bastion-agent" version > /dev/null 2>&1 || return 1
    cp "$work/new/bastion-agent" "$program.new" && chmod 0755 "$program.new" && mv "$program.new" "$program"
}

# Mit dem Token, so wie bei jeder anderen Installation. 0 = geladen, 1 = später noch einmal, 2 = das Token gilt nicht (mehr).
with_token() {
    local first line url sum
    load "$server/install/$token.homeassistant.list" "$work/list"
    [ "$status" != 404 ] || load "$server/install/$token.list" "$work/list"
    case "$status" in
        200) ;;
        404) problem="Der Server kennt das Installations-Token nicht (mehr). Bitte in Bastion ein neues erzeugen und hier eintragen."; return 2 ;;
        certificate) problem="Das Zertifikat des Servers passt nicht zum eingetragenen Fingerabdruck."; return 2 ;;
        000) problem="Der Server $server ist nicht erreichbar. $(reason)"; return 1 ;;
        *) problem="Der Server $server antwortet mit dem Fehler $status."; return 1 ;;
    esac
    first=$(head -n 1 "$work/list" | tr -d '\r')
    case "$first" in
        active) ;;
        expired) problem="Das Installations-Token ist abgelaufen. Bitte in Bastion ein neues erzeugen und hier eintragen."; return 2 ;;
        revoked) problem="Das Installations-Token wurde widerrufen. Bitte in Bastion ein neues erzeugen und hier eintragen."; return 2 ;;
        exhausted) problem="Mit dem Installations-Token sind schon so viele Geräte angemeldet, wie es erlaubt. Bitte in Bastion ein neues erzeugen und hier eintragen."; return 2 ;;
        *) problem="Unter $server antwortet nicht Bastion, sondern vermutlich ein Proxy oder eine Anmeldeseite."; return 1 ;;
    esac
    line=$(tr -d '\r' < "$work/list" | grep "^$rid ") || { problem="Das Installations-Token gilt nicht für Home Assistant, oder auf dem Server fehlt das Agent-Paket ($rid)."; return 2; }
    url=${line#* }; sum=${url##* }; url=${url%% *}
    say "Lade den Agent von $server ..."
    load "$url" "$work/agent.tar.gz"
    [ "$status" = 200 ] || { problem="Das Agent-Paket ließ sich nicht laden ($status). $(reason)"; return 1; }
    [ "$(sha256sum < "$work/agent.tar.gz" | cut -d ' ' -f 1)" = "$(echo "$sum" | tr 'A-F' 'a-f')" ] || { problem="Die Prüfsumme des Agent-Pakets stimmt nicht."; return 1; }
    unpack || { problem="Das Agent-Paket ließ sich nicht entpacken."; return 1; }
}

# Ist das Gerät schon angemeldet, gibt der Server das Paket auch ohne Token heraus.
with_identity() {
    [ -f "$folder/state.json" ] || return 1
    jq -r '"X-Bastion-Agent-Id: \(.AgentId)\nX-Bastion-Agent-Secret: \(.AgentSecret)"' "$folder/state.json" > "$work/headers" 2> /dev/null || return 1
    load "$server/api/agent/update/$rid" "$work/agent.tar.gz" "$work/headers"
    [ "$status" = 200 ] && unpack
}

# Eine andere Adresse heißt: ein anderer Server. Die Anmeldung am bisherigen gilt dort nicht.
if [ -f "$folder/state.json" ]; then
    before=$(jq -r '.ServerUrl // ""' "$folder/state.json" 2> /dev/null)
    before=${before%/}
    if [ -n "$before" ] && [ "${before,,}" != "${server,,}" ]; then
        say "Die Server-Adresse hat sich geändert, das Gerät meldet sich dort neu an."
        mv -f "$folder/state.json" "$folder/state.before.json"
    fi
fi

wait=10
until usable; do
    if with_identity; then break; fi
    with_token
    case $? in
        0) break ;;
        2) stop "$problem" ;;
    esac
    say "$problem Neuer Versuch in $wait Sekunden."
    # So bleibt die App beim Beenden ansprechbar.
    sleep "$wait" & wait $!
    wait=$((wait * 2)); [ "$wait" -le 600 ] || wait=600
done

rm -rf "$work"
trap - EXIT
export BASTION_DATA_DIR=$folder BASTION_SERVER_URL=$server BASTION_ENROLLMENT_TOKEN=$token BASTION_SERVER_THUMBPRINT=$fingerprint BASTION_LOG_STDERR=1
umask 022
exec "$program" supervise
