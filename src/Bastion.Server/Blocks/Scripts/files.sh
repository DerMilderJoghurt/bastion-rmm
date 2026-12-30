# Dateien verteilen. quellen: je Zeile „Prüfsumme;Größe;Weg am Server;Name“. nachbarn: Adressen von Geräten am selben Standort, die die Dateien schon haben.
summe() { if command -v sha256sum >/dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -c1-64; }
zurueck() {
    titel=$(basename "$1")
    [ -f "$1" ] || return 0
    # Nur was Bastion selbst angelegt hat und seitdem niemand geändert hat, verschwindet wieder.
    [ "$(summe "$1")" = "$2" ] && rm -f "$1"
    return 0
}
[ "$modus" = revert ] && { zurueckstellen; [ -f "$merk" ] && { grep -v '^#zip-' "$merk" > "$merk.neu"; mv "$merk.neu" "$merk"; }; fertig; }
[ "$desktop" = true ] && { zeile "Ordner am Gerät" failed "Den Schreibtisch aller Benutzer gibt es nur unter Windows."; fertig; }
ziel=${ziel%/}
case $ziel in /?*) ;; *) zeile "Ordner am Gerät" failed "Das ist kein vollständiger Pfad: $ziel"; fertig ;; esac
data=/var/lib/bastion-agent; mac && data="/Library/Application Support/BastionRMM"
feld() { sed -n "s/.*\"$2\": *\"\([^\"]*\)\".*/\1/p" "$data/$1" 2>/dev/null | head -n 1; }
server=$(feld state.json ServerUrl); [ -n "$server" ] || server=$(feld config.json ServerUrl); server=${server%/}
abdruck=$(feld config.json ServerCertificateThumbprint | tr '[:lower:]' '[:upper:]' | tr -cd '0-9A-F')
arbeit=$(mktemp -d) || exit 1
trap 'rm -rf "$arbeit"' EXIT
chmod 700 "$arbeit"
zert=""
if [ -n "$abdruck" ]; then
    # Eigenes Zertifikat des Servers: erst den Fingerabdruck vergleichen, dann nur diesem vertrauen.
    wirt=$(printf '%s' "$server" | sed 's#^https://##; s#/.*##'); case $wirt in *:*) ;; *) wirt=$wirt:443 ;; esac
    openssl s_client -connect "$wirt" -servername "${wirt%%:*}" </dev/null 2>/dev/null | openssl x509 > "$arbeit/server.pem" 2>/dev/null
    if [ "$(openssl x509 -in "$arbeit/server.pem" -noout -fingerprint -sha256 2>/dev/null | cut -d = -f 2 | tr -cd '0-9A-F')" = "$abdruck" ]; then zert="$arbeit/server.pem"; fi
fi
# hole PRÜFSUMME WEG: legt die Datei als $arbeit/PRÜFSUMME ab
hole() {
    [ -f "$arbeit/$1" ] && return 0
    printf '%s\n' "$nachbarn" | while read -r n; do
        [ -n "$n" ] || continue
        curl -fsS --noproxy '*' --connect-timeout 5 --max-time 3600 -o "$arbeit/teil" "$n/$1" 2>/dev/null && [ "$(summe "$arbeit/teil" | tr '[:lower:]' '[:upper:]')" = "$1" ] && { mv "$arbeit/teil" "$arbeit/$1"; break; }
    done
    [ -f "$arbeit/$1" ] && { nachbar=1; return 0; }
    rm -f "$arbeit/teil"; n=0
    while :; do
        n=$((n + 1))
        code=$(printf 'url = "%s%s"\n' "$server" "$2" | curl -sS ${zert:+--cacert "$zert"} --connect-timeout 20 --speed-limit 100 --speed-time 120 -C - -o "$arbeit/teil" -w '%{http_code}' -K - 2>"$arbeit/fehler")
        case $code in
            200|206|416) break ;;
            503) rm -f "$arbeit/teil"; [ $n -gt 120 ] && return 1; sleep 20 ;;
            000) [ $n -gt 8 ] && return 1; sleep 5 ;;
            *) printf 'HTTP %s' "$code" > "$arbeit/fehler"; return 1 ;;
        esac
    done
    [ "$(summe "$arbeit/teil" | tr '[:lower:]' '[:upper:]')" = "$1" ] || { echo "Die Prüfsumme stimmt nicht, die Datei wurde verworfen." > "$arbeit/fehler"; return 1; }
    mv "$arbeit/teil" "$arbeit/$1"
}
# lege VON NACH NAME
lege() {
    soll=$(summe "$1")
    if [ -f "$2" ] && [ "$(summe "$2")" = "$soll" ]; then behalte "$2"; [ -n "$3" ] && zeile "$3" ok "$2"; return 0; fi
    if [ -e "$2" ] && [ "$vorhanden" = Behalten ]; then behalte "$2"; [ -n "$3" ] && zeile "$3" info "Es gibt schon eine andere Datei, sie bleibt."; return 0; fi
    [ -e "$2" ] || merke "$2" "$soll"
    behalte "$2"; mkdir -p "$(dirname "$2")" && cp "$1" "$2" && chmod 644 "$2" || { [ -n "$3" ] && zeile "$3" failed "Das Kopieren ging nicht."; return 1; }
    frisch=$((frisch + 1)); [ -n "$3" ] && zeile "$3" changed "$2"
    return 0
}
frisch=0; nachbar=0
while IFS=';' read -r sha groesse weg name; do
    [ -n "$name" ] || continue
    sha=$(printf '%s' "$sha" | tr '[:lower:]' '[:upper:]'); zip=""; case $name in *.zip|*.ZIP) [ "$entpacken" = true ] && zip=1 ;; esac
    if [ "$modus" = check ]; then
        if [ -n "$zip" ]; then if gemerkt | grep -q "^#zip-$sha"; then zeile "$name" ok; else zeile "$name" diff "Noch nicht entpackt"; fi
        elif [ ! -f "$ziel/$name" ]; then zeile "$name" diff "Fehlt"
        elif [ "$(summe "$ziel/$name" | tr '[:lower:]' '[:upper:]')" != "$sha" ] && [ "$vorhanden" != Behalten ]; then zeile "$name" diff "Andere Fassung"
        else zeile "$name" ok "$ziel/$name"; fi
        continue
    fi
    if [ -z "$zip" ] && [ -f "$ziel/$name" ] && [ "$(summe "$ziel/$name" | tr '[:lower:]' '[:upper:]')" = "$sha" ]; then behalte "$ziel/$name"; zeile "$name" ok "$ziel/$name"; continue; fi
    if ! hole "$sha" "$weg"; then zeile "$name" failed "$(tail -c 300 "$arbeit/fehler" 2>/dev/null)"; continue; fi
    if [ -z "$zip" ]; then lege "$arbeit/$sha" "$ziel/$name" "$name"; continue; fi
    mkdir -p "$arbeit/aus"
    if command -v unzip >/dev/null; then unzip -qo "$arbeit/$sha" -d "$arbeit/aus" >/dev/null 2>"$arbeit/fehler"
    elif command -v python3 >/dev/null; then python3 -I -m zipfile -e "$arbeit/$sha" "$arbeit/aus" 2>"$arbeit/fehler"
    else echo "Zum Entpacken fehlt das Programm unzip." > "$arbeit/fehler"; false; fi || { zeile "$name" failed "$(tail -c 300 "$arbeit/fehler")"; rm -rf "$arbeit/aus"; continue; }
    vor=$frisch; zahl=0
    find "$arbeit/aus" -type f > "$arbeit/liste"
    while IFS= read -r f; do zahl=$((zahl + 1)); lege "$f" "$ziel/${f#"$arbeit/aus/"}" ""; done < "$arbeit/liste"
    rm -rf "$arbeit/aus"; merke "#zip-$sha" 1
    if [ $frisch -gt $vor ]; then zeile "$name" changed "$zahl Dateien, $((frisch - vor)) davon neu"; else zeile "$name" ok "$zahl Dateien"; fi
done <<ENDE
$quellen
ENDE
zurueckstellen
if [ "$modus" != check ] && [ -n "$danach" ] && [ $frisch -gt 0 ] && [ -z "$schlecht" ]; then
    aus=$(cd "$ziel" && printf '%s\n' "$danach" | sh 2>&1); code_danach=$?
    if [ $code_danach = 0 ]; then zeile "Befehl danach" changed "$(printf '%s' "$aus" | tail -c 400)"; else zeile "Befehl danach" failed "$(printf '%s' "$aus" | tail -c 400) ($code_danach)"; fi
fi
wert nachbar "$nachbar"
fertig
