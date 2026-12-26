#!/bin/sh
# Entfernt den Bastion Agent restlos: Dienst, Programm, Daten, Logs, Zusatzprogramme und Einträge im Startmenü.
# Läuft auch, wenn der Agent kaputt oder schon halb entfernt ist.
# Aufruf: sudo sh uninstall.sh [--yes]     --yes = ohne Rückfrage, für unbeaufsichtigte Läufe
# Ende mit 0 = alles weg, 1 = etwas ist geblieben (steht in der Ausgabe), 2 = nicht ausgeführt.

unit=/etc/systemd/system/bastion-agent.service
guard=/etc/systemd/system/bastion-agent-guard
cron=/etc/cron.d/bastion-agent
program=/opt/bastion-agent
data=/var/lib/bastion-agent
sockets=/run/bastion-agent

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

# systemd beendet mit dem Dienst alle seine Prozesse. Läuft das Skript in der Shell von Bastion, muss es vorher heraus.
# Im Container (LXC) nimmt die oberste Gruppe keine Prozesse auf, dort geht init.scope.
in_service() { grep -q 'bastion-agent\.service' /proc/self/cgroup 2>/dev/null; }
leave_service() {
    for group in /sys/fs/cgroup /sys/fs/cgroup/init.scope /sys/fs/cgroup/systemd /sys/fs/cgroup/unified; do
        in_service || return 0
        if [ -w "$group/cgroup.procs" ]; then echo $$ > "$group/cgroup.procs"; fi
    done 2>/dev/null
    ! in_service
}

# Zuerst der Zeitplan, sonst startet er den Agent wieder.
stop_guard() {
    rm -f "$cron"
    if [ -e "$guard.timer" ] && command -v systemctl > /dev/null 2>&1; then limited 30 systemctl disable --now bastion-agent-guard.timer > /dev/null; fi
    rm -f "$guard.timer" "$guard.service" /etc/systemd/system/timers.target.wants/bastion-agent-guard.timer
}

stop_service() {
    command -v systemctl > /dev/null 2>&1 || return 0
    systemctl disable bastion-agent > /dev/null 2>&1
    limited 45 systemctl stop bastion-agent > /dev/null
}

# Prozesse aus dem Ordner des Agents: ein hängender Dienst, der Wächter eines Updates, das Agent-Fenster.
own_processes() {
    for p in /proc/[0-9]*; do
        case "$(readlink "$p/exe" 2>/dev/null)" in "$program"/*) echo "${p#/proc/}" ;; esac
    done
}

# Ein RustDesk, das Bastion installiert hat, geht mit. Ein übernommenes bleibt, nur das Passwort von Bastion gilt nicht mehr.
release_rustdesk() {
    state="$data/rustdesk.json"
    [ -f "$state" ] && [ -x /usr/bin/rustdesk ] || return 0
    if grep -q '"Installed":true' "$state"; then
        echo "RustDesk wird entfernt, Bastion hatte es installiert."
        export DEBIAN_FRONTEND=noninteractive
        if command -v apt-get > /dev/null 2>&1; then limited 600 apt-get purge -y rustdesk > /dev/null
        elif command -v zypper > /dev/null 2>&1; then limited 600 zypper --non-interactive remove rustdesk > /dev/null
        elif command -v dnf > /dev/null 2>&1; then limited 600 dnf remove -y rustdesk > /dev/null
        elif command -v yum > /dev/null 2>&1; then limited 600 yum remove -y rustdesk > /dev/null
        fi
        [ ! -x /usr/bin/rustdesk ] || problems="$problems
  RustDesk ließ sich nicht entfernen"
    else reset_rustdesk /usr/bin/rustdesk; fi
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

homes() { { getent passwd 2>/dev/null || cat /etc/passwd; } | awk -F: '($3 == 0 || $3 >= 1000) && $6 ~ /^\/./ { print $6 }' | sort -u; }

remove_files() {
    rm -f "$unit" /etc/systemd/system/multi-user.target.wants/bastion-agent.service
    rm -rf "$unit.d"
    rm -f /usr/share/applications/bastion-agent-connect.desktop /usr/share/applications/bastion-agent-window.desktop
    if command -v update-desktop-database > /dev/null 2>&1; then update-desktop-database -q /usr/share/applications 2>/dev/null; fi
    if command -v systemctl > /dev/null 2>&1; then systemctl daemon-reload > /dev/null 2>&1; systemctl reset-failed bastion-agent > /dev/null 2>&1; fi
    rm -rf "$program" "$data" "$sockets"
    rm -rf /tmp/bastion-brew-* /tmp/bastion-cron-* /tmp/CoreFxPipe_bastion-*
    homes | while IFS= read -r home; do
        desktop=$(sed -n 's/^ *XDG_DESKTOP_DIR="\$HOME\/\([^"]*\)".*/\1/p' "$home/.config/user-dirs.dirs" 2>/dev/null | tail -n 1)
        rm -f "$home/${desktop:-Desktop}/bastion-agent-window.desktop"
        rm -rf "$home/.net/bastion-agent" "$home/.net/bastion-agent-previous" "$home/.net/bastion-agent.new" "$home/.net/bastion-agent-dotnet"
        rm -f "$home/.config/Bastion/agent-window.json" "$home/.config/Bastion/agent-window-search.json" "$home/.local/share/bastion/remote-desktop"
        rmdir "$home/.net" "$home/.config/Bastion" "$home/.local/share/bastion" 2>/dev/null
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

    # Merker: Der Dienst meldet sich beim Beenden in Bastion ab.
    if [ -d "$data" ]; then touch "$data/uninstalling" 2>/dev/null; fi
    stop_guard
    leave_service || again=1
    # Nimmt das Beenden des Dienstes dieses Skript doch mit, ist so schon alles weg. Danach läuft es noch einmal für das, was der Agent zuletzt schrieb.
    if [ "$again" = 1 ]; then remove_files; fi
    stop_service
    for signal in TERM KILL; do
        for pid in $(own_processes); do kill -s "$signal" "$pid" 2>/dev/null; done
        sleep 1
    done
    release_rustdesk
    remove_files

    for path in "$unit" "$guard.timer" "$guard.service" "$cron" "$program" "$data" "$sockets"; do
        if [ -e "$path" ]; then problems="$problems
  $path"; fi
    done
    tasks=$(ls -d /etc/cron.d/bastion-task-* /etc/systemd/system/bastion-task-*.timer 2>/dev/null)
    if [ -n "$tasks" ]; then echo "Aufgaben, die du mit Bastion angelegt hast, bleiben erhalten:"; echo "$tasks"; fi
    if [ -n "$problems" ]; then echo "Nicht alles ließ sich entfernen:$problems" >&2; exit 1; fi
    echo "Bastion Agent restlos entfernt."
}

# Erst jetzt loslegen: Bricht der Download ab, passiert nichts.
main "$@"
