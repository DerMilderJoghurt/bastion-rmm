# Aufräumen. modus=check zeigt nur, wie viel frei würde. Alles in KB.
summe=0
mb() { if [ "$1" -ge 1048576 ]; then awk -v n="$1" 'BEGIN{printf "%.1f GB", n/1048576}' | tr . ,; else echo "$(($1 / 1024)) MB"; fi; }
gross() { du -sk "$@" 2>/dev/null | awk '{n+=$1} END{print n+0}'; }
dazu_() { summe=$((summe + $2)); zeile "$1" info "$(mb "$2")"; }
vorher=$(df -Pk / | awk 'NR==2{print $4}')
alte() { # alte TITEL TAGE ORDNER…
    t=$1; tage=$2; shift 2; n=0
    for o in "$@"; do
        [ -d "$o" ] && [ ! -L "$o" ] || continue
        k=$(find "$o" -xdev -type f -mtime +"$tage" -exec du -k {} + 2>/dev/null | awk '{n+=$1} END{print n+0}'); n=$((n + k))
        [ "$modus" = check ] || { find "$o" -xdev -type f -mtime +"$tage" -exec rm -f {} + 2>/dev/null; find "$o" -xdev -mindepth 1 -type d -empty -mtime +"$tage" -exec rmdir {} + 2>/dev/null; }
    done
    dazu_ "$t" $n
}
if mac; then heime=/Users; else heime=/home; fi
if [ "${temp:-true}" = true ]; then alte "Temporäre Dateien" 7 /tmp /var/tmp /private/tmp; fi
if [ "$papierkorb" = true ]; then
    n=0; for h in "$heime"/* /root; do
        if mac; then p="$h/.Trash"; else p="$h/.local/share/Trash"; fi
        [ -d "$p" ] && [ ! -L "$p" ] || continue
        n=$((n + $(gross "$p"))); [ "$modus" = check ] || find "$p" -mindepth 1 -maxdepth 2 -exec rm -rf {} + 2>/dev/null
    done; dazu_ "Papierkorb" $n
fi
if [ "$updates" = true ]; then
    if command -v apt-get >/dev/null 2>&1; then n=$(gross /var/cache/apt/archives); [ "$modus" = check ] || apt-get clean >/dev/null 2>&1; dazu_ "Heruntergeladene Pakete" $n
        if [ "$modus" = check ]; then a=$(apt-get -s autoremove 2>/dev/null | grep -c '^Remv'); zeile "Nicht mehr benötigte Pakete" info "$a Pakete"
        elif aus=$(DEBIAN_FRONTEND=noninteractive apt-get -y autoremove 2>&1); then zeile "Nicht mehr benötigte Pakete" info "Entfernt"; else zeile "Nicht mehr benötigte Pakete" failed "$(printf '%s' "$aus" | tail -n 1)"; fi
    elif command -v dnf >/dev/null 2>&1; then n=$(gross /var/cache/dnf); [ "$modus" = check ] || dnf -y clean packages >/dev/null 2>&1; dazu_ "Heruntergeladene Pakete" $n; fi
    if mac; then n=$(gross /Library/Updates); zeile "Heruntergeladene Updates" info "$(mb "$n"), räumt macOS selbst auf"; fi
fi
if [ "$abbilder" = true ]; then
    alte "Speicherabbilder und Fehlerberichte" 7 /var/crash /var/lib/systemd/coredump /Library/Logs/DiagnosticReports
    if command -v journalctl >/dev/null 2>&1; then n=$(gross /var/log/journal); if [ "$modus" = check ]; then zeile "Systemprotokoll" info "$(mb "$n"), davon bleiben 200 MB"; else journalctl --vacuum-size=200M >/dev/null 2>&1; dazu_ "Systemprotokoll" $((n - $(gross /var/log/journal))); fi; fi
fi
[ "$alteProfile" = true ] && zeile "Alte Profile" info "Gibt es nur unter Windows"
jetzt=$(df -Pk / | awk 'NR==2{print $4}')
wert freiMb $((summe / 1024)); wert plattefreiMb $((jetzt / 1024))
if [ "$modus" = check ]; then satz="$(mb $summe) würden frei"; else satz="$(mb $summe) frei gemacht"; fi
[ -n "$schlecht" ] && satz="$satz, nicht alles ging"
fertig "$satz"
