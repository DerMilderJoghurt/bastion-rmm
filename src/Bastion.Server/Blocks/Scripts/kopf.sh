# Steht vor jedem Baustein für Linux und macOS. Eingaben sind Umgebungsvariablen, was leer ist, fehlt.
#   modus: check = nur nachsehen, apply = herstellen, revert = alles zurückstellen
export LC_ALL=C PATH="$PATH:/usr/sbin:/sbin:/usr/local/bin:/opt/homebrew/bin"
modus=${modus:-apply}
merk=/var/lib/bastion-vorgaben/$baustein; [ "$(uname)" = Darwin ] && merk="/Library/Application Support/Bastion/Vorgaben/$baustein"
zeilen=""; anders=""; neu=""; schlecht=""; werte=""
mac() { [ "$(uname)" = Darwin ]; }
json() { printf '%s' "$1" | tr '\n\r\t' '   ' | tr -d '\000-\037' | sed 's/\\/\\\\/g; s/"/\\"/g'; }
dazu() { if [ -z "$1" ]; then printf '%s' "$2"; else printf '%s, %s' "$1" "$2"; fi; }
# zeile NAME ZUSTAND TEXT
zeile() {
    zeilen="$zeilen${zeilen:+,}{\"name\":\"$(json "$1")\",\"state\":\"$2\",\"text\":\"$(json "$3")\"}"
    case $2 in diff) anders=$(dazu "$anders" "$1") ;; changed) neu=$(dazu "$neu" "$1") ;; failed) schlecht=$(dazu "$schlecht" "$1") ;; esac
}
wert() { werte="$werte,\"$1\":$2"; }
# Gemerkt wird je Zeile „Schlüssel<Tab>alter Wert“, nur der Stand vor Bastion.
merke() { mkdir -p "$(dirname "$merk")"; touch "$merk"; chmod 600 "$merk"; grep -q "^$(printf '%s' "$1" | sed 's/[][\.*^$/]/\\&/g')	" "$merk" || printf '%s\t%s\n' "$1" "$2" >> "$merk"; }
gemerkt() { [ -f "$merk" ] && cat "$merk"; return 0; }
vergiss() { [ -f "$merk" ] || return 0; awk -F '\t' -v k="$1" '$1 != k' "$merk" > "$merk.neu" && mv "$merk.neu" "$merk"; }
behalten=""
behalte() { behalten="$behalten|$1|"; }
# Stellt zurück, was die Vorgabe nicht mehr nennt. Der Baustein bringt dafür „zurueck SCHLÜSSEL ALTERWERT“ mit und nennt den Namen für die Anzeige in „titel“.
zurueckstellen() {
    [ "$modus" = check ] && return 0
    [ "$modus" = revert ] || [ "$aufraeumen" = true ] || return 0
    while IFS='	' read -r k alt; do
        case $k in ""|"#"*) continue ;; esac
        case $behalten in *"|$k|"*) continue ;; esac
        titel=$k; if zurueck "$k" "$alt" >/dev/null 2>&1; then vergiss "$k"; zeile "$titel" changed "Zurückgestellt"; else zeile "$titel" failed "Zurückstellen ging nicht."; fi
    done <<ENDE
$(gemerkt)
ENDE
}
liste() { printf '%s\n' "$1" | tr -d '\r' | sed 's/^[[:space:]]*//; s/[[:space:]]*$//' | grep -v '^#' | grep -v '^$'; return 0; }
teil() { printf '%s' "$1" | cut -d ';' -f "$2" | sed 's/^[[:space:]]*//; s/[[:space:]]*$//'; }
fertig() {
    status=ok; code=0; satz=$1
    if [ -n "$schlecht" ]; then status=error; code=1; satz=${satz:-"Fehlgeschlagen: $schlecht"}
    elif [ -n "$anders" ]; then status=warn; code=2; satz=${satz:-"Abweichung: $anders"}
    elif [ -n "$neu" ]; then satz=${satz:-"Geändert: $neu"}
    else satz=${satz:-"Alles wie vorgegeben"}; fi
    printf '{"status":"%s","summary":"%s","output":{"rows":[%s]%s}}\n' "$status" "$(json "$satz")" "$zeilen" "$werte"
    exit $code
}
