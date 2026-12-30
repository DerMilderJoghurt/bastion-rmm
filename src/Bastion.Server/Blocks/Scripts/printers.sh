# Drucker je Zeile: Name; Adresse; Treiber. Ohne Treiber nimmt CUPS den Druck ohne Treiber (IPP Everywhere).
if ! command -v lpadmin >/dev/null 2>&1; then zeile CUPS failed "CUPS ist nicht installiert."; fertig; fi

if [ "$modus" != revert ]; then
    while IFS= read -r l; do
        [ -n "$l" ] || continue
        name=$(teil "$l" 1); adresse=$(teil "$l" 2); treiber=$(teil "$l" 3)
        kurz=$(printf '%s' "$name" | tr -c 'A-Za-z0-9_\n-' '_')
        case $adresse in "") zeile "$name" failed "Die Adresse fehlt."; continue ;; \\\\*) adresse="smb:$(printf '%s' "$adresse" | tr '\\' '/')" ;; *://*) ;; *) adresse="ipp://$adresse/ipp/print" ;; esac
        behalte "$kurz"
        if lpstat -v "$kurz" 2>/dev/null | grep -qF "$adresse"; then zeile "$name" ok; continue; fi
        if [ "$modus" = check ]; then zeile "$name" diff "Fehlt"; continue; fi
        lpstat -v "$kurz" >/dev/null 2>&1 || merke "$kurz" neu
        if aus=$(lpadmin -p "$kurz" -D "$name" -v "$adresse" -m "${treiber:-everywhere}" -E 2>&1); then zeile "$name" changed "Angelegt"; else zeile "$name" failed "$aus"; fi
    done <<ENDE
$(liste "$drucker")
ENDE
fi
zurueck() { lpadmin -x "$1"; }
zurueckstellen
fertig
