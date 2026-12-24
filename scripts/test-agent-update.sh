#!/usr/bin/env bash
# Prüft, ob sich lange nicht verbundene Agents noch aktualisieren: Veröffentlichte alte Agents melden sich am Server aus diesem Stand an und
# müssen sich selbst auf den Agent aus diesem Stand bringen. Läuft nur unter Linux, dort startet eine Schleife den Agent neu statt systemd.
#   ./scripts/test-agent-update.sh [Release:Agent-Version ...]
# Braucht .NET SDK, curl, psql und eine leere PostgreSQL-Datenbank:
#   BASTION_TEST_DB="Host=localhost;Database=bastion_update;Username=bastion;Password=bastion"  (dazu PGHOST, PGDATABASE, PGUSER, PGPASSWORD für psql)
set -euo pipefail
cd "$(dirname "$0")/.."
# Der älteste veröffentlichte, der sich selbst aktualisieren kann, und spätere. 0.2.0 und älter konnten das noch nicht.
[ $# -gt 0 ] || set -- v0.59.1:0.57.0 v0.65.0:0.61.3 v0.67.0:0.65.0 v0.68.6:0.70.0
db="${BASTION_TEST_DB:?Verbindung zur Datenbank fehlt}"
repo="${BASTION_TEST_REPO:-DerMilderJoghurt/bastion-rmm}" port="${BASTION_TEST_PORT:-8099}" limit="${BASTION_TEST_SECONDS:-240}"
version="$(sed -n 's:.*<AgentVersion>\(.*\)</AgentVersion>.*:\1:p' AgentVersion.props)"
token="test-$(head -c 24 /dev/urandom | od -An -tx1 | tr -d ' \n')"
work="$(mktemp -d)"
pids=()
finish() {
  local code=$?
  touch "$work/stop"
  [ ${#pids[@]} -eq 0 ] || kill "${pids[@]}" 2>/dev/null || true
  pkill -f "^$work/" 2>/dev/null || true
  wait 2>/dev/null || true
  if [ $code -ne 0 ]; then for log in "$work"/*.log; do echo "== ${log##*/}"; tail -n 40 "$log"; done; fi
  rm -rf "$work"
  exit $code
}
trap finish EXIT
value() { psql -XtAc "$1"; }

[ -z "$(value "select to_regclass('agents')")" ] || { echo "Die Datenbank ist nicht leer." >&2; exit 1; }

echo "Baue Agent $version und Server"
mkdir -p "$work/packages" "$work/new"
dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r linux-x64 -o "$work/new" -v quiet --nologo
cp packaging/linux/* packaging/unix/* "$work/new/"
chmod 0755 "$work/new/bastion-agent" "$work/new"/*.sh
tar -czf "$work/packages/bastion-agent-linux-x64.tar.gz" -C "$work/new" --owner=0 --group=0 .
dotnet publish src/Bastion.Server/Bastion.Server.csproj -c Release -o "$work/server" -v quiet --nologo

(cd "$work/server" && ConnectionStrings__Default="$db" \
  Bastion__Tls__Mode=Off Bastion__Tls__HttpPort="$port" Bastion__Tls__DataDirectory="$work/data" Bastion__EnrollmentToken="$token" Bastion__AgentPackagesPath="$work/packages" \
  Bastion__Admin__Username=test Bastion__Admin__Password="$token" exec dotnet Bastion.Server.dll) > "$work/server.log" 2>&1 &
pids+=($!)
for _ in $(seq 60); do kill -0 "${pids[0]}" 2>/dev/null || break; curl -sf -o /dev/null "http://127.0.0.1:$port/login" && break; sleep 1; done
curl -sf -o /dev/null "http://127.0.0.1:$port/login" || { echo "Der Server startet nicht." >&2; exit 1; }

old=()
for entry in "$@"; do
  release="${entry%%:*}" agent="${entry##*:}"
  [ "$agent" != "$version" ] || continue
  old+=("$agent")
  dir="$work/agent-$agent"
  mkdir -p "$dir/data"
  curl -sSfL --retry 3 "https://github.com/$repo/releases/download/$release/bastion-agent-$agent-linux-x64.tar.gz" | tar -xz -C "$dir"
  # Nach dem Update beendet sich der Agent, im Betrieb startet ihn systemd wieder.
  (cd "$dir" && export BASTION_DATA_DIR="$dir/data" Bastion__ServerUrl="http://127.0.0.1:$port" Bastion__EnrollmentToken="$token" Bastion__AllowInsecureHttp=true
    while [ ! -e "$work/stop" ]; do "$dir/bastion-agent" || true; sleep 1; done) > "$work/agent-$agent.log" 2>&1 &
  pids+=($!)
done

echo "Warte auf ${#old[@]} alte Agents: ${old[*]}"
done_count=0
for _ in $(seq "$limit"); do
  done_count="$(value "select count(*) from agents where agent_version = '$version'")"
  [ "$done_count" -lt "${#old[@]}" ] || break
  sleep 1
done
[ "$(value 'select count(*) from agents')" -eq "${#old[@]}" ] || { echo "Es sind nicht genau ${#old[@]} Geräte angemeldet." >&2; exit 1; }
failed=0
for agent in "${old[@]}"; do
  log="$work/agent-$agent.log"
  id="$(grep -ohiE '[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}' "$work/agent-$agent/data/"*.json | head -n1)"
  now="$(value "select agent_version from agents where id = '$id'")"
  if [ "$now" = "$version" ]; then echo "ok      $agent → $now"; else echo "FEHLER  $agent steht auf ${now:-unbekannt}"; failed=1; fi
done
exit $failed
