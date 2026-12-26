#!/bin/sh
# Entfernt den Bastion Agent restlos: Dienst, Programm, Daten, Logs, Zusatzprogramme und Freigaben.
# Läuft auch, wenn der Agent kaputt oder schon halb entfernt ist.
# Aufruf: sudo sh uninstall.sh [--yes]     --yes = ohne Rückfrage, für unbeaufsichtigte Läufe
# Ende mit 0 = alles weg, 1 = etwas ist geblieben (steht in der Ausgabe), 2 = nicht ausgeführt.

plist=/Library/LaunchDaemons/de.bastion-rmm.agent.plist
guard=/Library/LaunchDaemons/de.bastion-rmm.agent.guard.plist
program=/usr/local/bastion-agent
data="/Library/Application Support/BastionRMM"
logs=/Library/Logs/BastionRMM
sockets=/var/run/bastion-agent
app="/Applications/Bastion Connect.app"
rustdesk="/Applications/RustDesk.app/Contents/MacOS/RustDesk"

confirm() {
    [ "$yes" = 1 ] && return 0
    # Kommt das Skript über „curl | sudo sh“, ist die Standardeingabe belegt.
    if ! (: < /dev/tty) 2>/dev/null; then echo "Hier kann niemand antworten. Ohne Rückfrage geht es mit --yes." >&2; exit 2; fi
    printf 'Bastion Agent auf „%s“ restlos entfernen? [j/N] ' "$(uname -n)" > /dev/tty
    read -r answer < /dev/tty || answer=
    case "$answer" in [jJyY]*) ;; *) echo "Abgebrochen."; exit 2 ;; esac
}

# Startet ein fremdes Programm, wartet aber höchstens $1 Sekunden.
limited() {
    seconds=$1; shift
    "$@" < /dev/null 2>/dev/null &
    job=$!
    (n=0; while [ "$n" -lt "$seconds" ] && kill -0 "$job" 2>/dev/null; do sleep 1; n=$((n + 1)); done; kill -9 "$job" 2>/dev/null) > /dev/null 2>&1 &
    wait "$job" 2>/dev/null
}

# Zuerst der Zeitplan, sonst startet er den Agent wieder.
stop_guard() {
    [ -e "$guard" ] || return 0
    limited 30 launchctl bootout system/de.bastion-rmm.agent.guard > /dev/null
    rm -f "$guard"
}

stop_service() {
    limited 45 launchctl bootout system/de.bastion-rmm.agent > /dev/null
}

# Bastion Connect nur, wenn der Agent es angelegt hat und es nicht selbst installiert ist.
own_app() { [ -f "$app/Contents/Resources/agent-version" ] && [ ! -f "/Library/Application Support/Bastion Connect/config.json" ]; }

# Prozesse aus dem Ordner des Agents: ein hängender Dienst, der Wächter eines Updates, das Agent-Fenster.
own_processes() {
    ps -axo pid=,comm= | while read -r pid path; do
        case "$path" in
            "$program"/*) echo "$pid" ;;
            "$app"/*) [ "$ours" = 1 ] && echo "$pid" ;;
        esac
    done
}

# Ein RustDesk, das Bastion installiert hat, geht mit. Ein übernommenes bleibt, nur das Passwort von Bastion gilt nicht mehr.
release_rustdesk() {
    state="$data/rustdesk.json"
    [ -f "$state" ] && [ -x "$rustdesk" ] || return 0
    if grep -q '"Installed":true' "$state"; then
        echo "RustDesk wird entfernt, Bastion hatte es installiert."
        limited 30 launchctl bootout system/com.carriez.RustDesk_service > /dev/null
        user=$(stat -f %u /dev/console 2>/dev/null)
        if [ "${user:-0}" != 0 ]; then limited 30 launchctl bootout "gui/$user/com.carriez.RustDesk_server" > /dev/null; fi
        rm -f /Library/LaunchDaemons/com.carriez.RustDesk_service.plist /Library/LaunchAgents/com.carriez.RustDesk_server.plist
        rm -rf /Applications/RustDesk.app /var/root/Library/Preferences/com.carriez.RustDesk
        [ ! -e /Applications/RustDesk.app ] || problems="$problems
  /Applications/RustDesk.app"
    else reset_rustdesk "$rustdesk"; fi
}

reset_rustdesk() {
    replaced=$(limited 30 "$1" --password "$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')" | tail -n 1)
    for key in custom-rendezvous-server key relay-server api-server approve-mode verification-method; do
        value=$(sed -n "s/.*\"$key\":\"\([^\"]*\)\".*/\1/p" "$state" | sed 's/\\u002B/+/g; s/\\u0026/\&/g')
        if [ "$key" = approve-mode ] && [ "$replaced" != "Done!" ]; then value=click; fi
        limited 30 "$1" --option "$key" "$value" > /dev/null
    done
    echo "RustDesk bleibt, das Passwort von Bastion gilt nicht mehr."
}

remove_files() {
    # Freigaben in „Datenschutz & Sicherheit“, solange macOS das Programm noch kennt.
    if [ -d "$program/Bastion Fernwartung.app" ]; then limited 20 tccutil reset All rmm.bastion.remote > /dev/null; fi
    rm -f "$plist"
    if [ "$ours" = 1 ]; then rm -rf "$app"; fi
    rm -rf "$program" "$data" "$logs" "$sockets"
    for folder in /tmp "${TMPDIR:-/tmp}" "$(getconf DARWIN_USER_TEMP_DIR 2>/dev/null || echo /tmp)"; do
        rm -rf "${folder%/}"/bastion-brew-* "${folder%/}"/bastion-rustdesk-* "${folder%/}"/CoreFxPipe_bastion-*
    done
    for home in /var/root /Users/*; do
        [ -d "$home" ] || continue
        rm -rf "$home/.net/bastion-agent" "$home/.net/bastion-agent-previous" "$home/.net/bastion-agent.new" "$home/.net/bastion-agent-dotnet"
        rm -f "$home/Library/Application Support/Bastion/agent-window.json" "$home/Library/Application Support/Bastion/agent-window-search.json"
        rmdir "$home/.net" "$home/Library/Application Support/Bastion" 2>/dev/null
    done
}

main() {
    yes=0; again=0; problems=
    for argument in "$@"; do
        case "$argument" in
            -y|--yes) yes=1 ;;
            --from-agent) yes=1; again=1 ;; # vom Agent selbst gestartet
            *) echo "Aufruf: sudo sh uninstall.sh [--yes]" >&2; exit 2 ;;
        esac
    done
    if [ "$(id -u)" -ne 0 ]; then echo "Bitte mit sudo ausführen." >&2; exit 2; fi
    confirm
    # Endet mit dem Agent auch das Fenster, in dem das Skript läuft, geht es trotzdem weiter.
    trap '' HUP PIPE TERM
    cd /
    ours=0; if own_app; then ours=1; fi

    # Merker: Der Dienst meldet sich beim Beenden in Bastion ab.
    if [ -d "$data" ]; then touch "$data/uninstalling" 2>/dev/null; fi
    stop_guard
    # Nimmt das Beenden des Dienstes dieses Skript doch mit, ist so schon alles weg. Danach läuft es noch einmal für das, was der Agent zuletzt schrieb.
    if [ "$again" = 1 ]; then remove_files; fi
    stop_service
    for signal in TERM KILL; do
        for pid in $(own_processes); do kill -s "$signal" "$pid" 2>/dev/null; done
        sleep 1
    done
    release_rustdesk
    remove_files

    for path in "$plist" "$guard" "$program" "$data" "$logs" "$sockets"; do
        if [ -e "$path" ]; then problems="$problems
  $path"; fi
    done
    if [ "$ours" = 1 ] && [ -e "$app" ]; then problems="$problems
  $app"; fi
    tasks=$(ls -d /Library/LaunchDaemons/de.bastion-rmm.task.*.plist 2>/dev/null)
    if [ -n "$tasks" ]; then echo "Aufgaben, die du mit Bastion angelegt hast, bleiben erhalten:"; echo "$tasks"; fi
    if [ -n "$problems" ]; then echo "Nicht alles ließ sich entfernen:$problems" >&2; exit 1; fi
    echo "Bastion Agent restlos entfernt."
}

# Erst jetzt loslegen: Bricht der Download ab, passiert nichts.
main "$@"
