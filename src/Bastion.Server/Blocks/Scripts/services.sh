# Dienste, die laufen müssen, je Zeile ein Name. Mit „!“ davor muss der Dienst aus sein.
if mac; then
    da() { launchctl print "system/$1" >/dev/null 2>&1; }
    laeuft() { launchctl print "system/$1" 2>/dev/null | grep -q 'state = running'; }
    selbst() { ! launchctl print-disabled system | grep -q "\"$1\" => \(true\|disabled\)"; }
    an() { launchctl enable "system/$1"; launchctl kickstart "system/$1"; }
    aus() { launchctl disable "system/$1"; launchctl kill TERM "system/$1"; }
else
    command -v systemctl >/dev/null 2>&1 || { zeile Dienste info "Dieses System hat kein systemd."; fertig; }
    da() { systemctl cat "$1" >/dev/null 2>&1; }
    laeuft() { systemctl is-active --quiet "$1"; }
    selbst() { case $(systemctl is-enabled "$1" 2>/dev/null) in disabled|masked) return 1 ;; esac; return 0; }
    an() { [ "$autostart" = true ] && ! selbst "$1" && { systemctl unmask "$1"; systemctl enable "$1"; }; systemctl start "$1"; }
    aus() { systemctl disable --now "$1"; }
fi
if [ "$modus" != revert ]; then
    while IFS= read -r l; do
        [ -n "$l" ] || continue
        weg=""; case $l in !*) weg=1; l=$(printf '%s' "$l" | sed 's/^!*[[:space:]]*//') ;; esac
        if ! da "$l"; then zeile "$l" "$([ -n "$weg" ] && echo ok || echo info)" "Gibt es auf diesem Gerät nicht"; continue; fi
        lief=nein; laeuft "$l" && lief=ja; von=nein; selbst "$l" && von=ja
        behalte "$l"
        if [ -n "$weg" ]; then gut=$([ $lief$von = neinnein ] && echo 1); else gut=$([ $lief = ja ] && { [ "$autostart" != true ] || [ $von = ja ]; } && echo 1); fi
        if [ -n "$gut" ]; then zeile "$l" ok; continue; fi
        if [ "$modus" = check ]; then zeile "$l" diff "$(if [ -n "$weg" ]; then echo "Läuft oder startet von selbst"; elif [ $lief = ja ]; then echo "Startet nicht von selbst"; else echo "Läuft nicht"; fi)"; continue; fi
        merke "$l" "$lief $von"
        if [ -n "$weg" ]; then a=$(aus "$l" 2>&1); sleep 2; if laeuft "$l"; then zeile "$l" failed "$a"; else zeile "$l" changed "Beendet"; fi
        else a=$(an "$l" 2>&1); sleep 2; if laeuft "$l"; then zeile "$l" changed "Gestartet"; else zeile "$l" failed "${a:-Der Dienst startet nicht.}"; fi; fi
    done <<ENDE
$(liste "$dienste")
ENDE
fi
zurueck() {
    case $2 in *" nein") if mac; then launchctl disable "system/$1"; else systemctl disable "$1"; fi ;; *) if mac; then launchctl enable "system/$1"; else systemctl enable "$1"; fi ;; esac
    case $2 in ja*) laeuft "$1" || an "$1" ;; *) if mac; then launchctl kill TERM "system/$1"; else systemctl stop "$1"; fi ;; esac
}
zurueckstellen
fertig
