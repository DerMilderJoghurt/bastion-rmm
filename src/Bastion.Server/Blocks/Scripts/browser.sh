# Dieselben Vorgaben als Datei. Chrome, Chromium und Edge lesen jede Datei im Ordner, Firefox nur policies.json.
[ "$(uname)" = Linux ] || { zeile Browser info "Auf dem Mac gehen Browser-Vorgaben nur mit einem Profil aus einer Geräteverwaltung."; fertig; }
esc() { json "$1"; }
marken() {
    printf '[{"toplevel_name":"%s"}' "$(esc "${lesezeichenOrdner:-Lesezeichen}")"
    liste "$lesezeichen" | while IFS= read -r l; do n=$(teil "$l" 1); u=$(teil "$l" 2); [ -n "$u" ] || { u=$n; n=${n#*://}; }; printf ',{"name":"%s","url":"%s"}' "$(esc "$n")" "$(esc "$u")"; done
    printf ']'
}
ids() { liste "$1" | sed 's/[; ].*//' | while IFS= read -r i; do printf '%s"%s%s"' "$k" "$(esc "$i")" "$2"; k=,; done; }
# chromium IDS LADEN FAVORITEN
chromium() {
    t=""
    [ -n "$startseite" ] && t="\"HomepageLocation\":\"$(esc "$startseite")\",\"HomepageIsNewTabPage\":false,\"RestoreOnStartup\":4,\"RestoreOnStartupURLs\":[\"$(esc "$startseite")\"]"
    [ -n "$lesezeichen" ] && t="$t${t:+,}\"$3\":$(marken)"
    [ -n "$(liste "$1")" ] && t="$t${t:+,}\"ExtensionInstallForcelist\":[$(ids "$1" ";$2")]"
    [ "$nurErlaubte" = true ] && t="$t${t:+,}\"ExtensionInstallBlocklist\":[\"*\"],\"ExtensionInstallAllowlist\":[$(ids "$1" "")]"
    printf '{%s}' "$t"
}
firefoxDatei() {
    t=""
    [ -n "$startseite" ] && t="\"Homepage\":{\"URL\":\"$(esc "$startseite")\",\"StartPage\":\"homepage\"}"
    [ -n "$lesezeichen" ] && t="$t${t:+,}\"ManagedBookmarks\":$(marken)"
    e=""; [ "$nurErlaubte" = true ] && e='"*":{"installation_mode":"blocked"}'
    e=$e$(liste "$firefoxErweiterungen" | { k=${e:+,}; while IFS= read -r l; do i=$(teil "$l" 1); u=$(teil "$l" 2); printf '%s"%s":{"installation_mode":"force_installed","install_url":"%s"}' "$k" "$(esc "$i")" "$(esc "${u:-https://addons.mozilla.org/firefox/downloads/latest/$i/latest.xpi}")"; k=,; done; })
    [ -n "$e" ] && t="$t${t:+,}\"ExtensionSettings\":{$e}"
    printf '{"policies":{%s}}' "$t"
}
# datei TITEL PFAD INHALT
datei() {
    if [ -f "$2" ] && [ "$(cat "$2")" = "$3" ]; then zeile "$1" ok; behalte "$2"; return; fi
    if [ "$modus" = check ]; then zeile "$1" diff "Nicht gesetzt"; return; fi
    behalte "$2"
    if [ -f "$2" ] && ! gemerkt | grep -q "^$2	"; then cp -p "$2" "$2.vor-bastion"; merke "$2" alt; else merke "$2" neu; fi
    if mkdir -p "$(dirname "$2")" && printf '%s' "$3" > "$2" && chmod 644 "$2"; then zeile "$1" changed "Gesetzt"; else zeile "$1" failed "Die Datei ließ sich nicht schreiben."; fi
}

if [ "$modus" != revert ]; then
    if [ "$chrome" = true ]; then
        c=$(chromium "$chromeErweiterungen" https://clients2.google.com/service/update2/crx ManagedBookmarks)
        datei Chrome /etc/opt/chrome/policies/managed/bastion.json "$c"; datei Chromium /etc/chromium/policies/managed/bastion.json "$c"
    fi
    [ "$edge" = true ] && datei Edge /etc/opt/edge/policies/managed/bastion.json "$(chromium "$edgeErweiterungen" https://edge.microsoft.com/extensionwebstorebase/v1/crx ManagedFavorites)"
    [ "$firefox" = true ] && datei Firefox /etc/firefox/policies/policies.json "$(firefoxDatei)"
fi
zurueck() { titel=$(basename "$1"); if [ "$2" = alt ] && [ -f "$1.vor-bastion" ]; then mv "$1.vor-bastion" "$1"; else rm -f "$1"; fi; }
zurueckstellen
fertig
