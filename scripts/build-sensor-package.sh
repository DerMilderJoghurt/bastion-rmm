#!/usr/bin/env bash
# Baut die Sensoren eines Projekts und legt je Sensor das unsignierte Paket ab: ZIP mit sensor.json und sensor.dll, für alle Systeme dasselbe. Ein Projekt
# mit mehreren Sensoren hat deren Angaben in sensors/*.json, sie teilen sich die DLL.
#   ./scripts/build-sensor-package.sh <src/Bastion.Sensors.Name> <Zielordner> [Ordner mit den Programmen aus build-sensor-programs.sh]
# Mit Programmen kommt deren Liste mit ins Paket. Ohne sie misst ein Agent ohne .NET (Linux, Mac, NAS, FreeBSD) nur mit seinen eingebauten Sensoren.
# Einen Sensor, den der Server selbst ausführt („server“ in der sensor.json), nennt es bastion-server-sensor-…, Programme braucht er keine.
# Danach signieren mit sign-sensor-package.sh.
set -euo pipefail
project="${1%/}" out="$2" programs="${3:-}" name="$(basename "${1%/}")"
shopt -s nullglob
manifests=("$project"/sensor.json "$project"/sensors/*.json)
[[ -f "${manifests[0]}" ]] || manifests=("${manifests[@]:1}")
[[ "$name" =~ ^Bastion\.Sensors\.[A-Za-z0-9]+$ && ${#manifests[@]} -gt 0 ]] || { echo "Das ist kein Sensor: $project" >&2; exit 1; }
[[ -z "$programs" || -f "$programs/programs.json" ]] || { echo "Dort liegen keine Programme: $programs" >&2; exit 1; }
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
dotnet build "$project/$name.csproj" -c Release -o "$work/build" --nologo -v quiet >&2
mkdir -p "$out"; out="$(cd "$out" && pwd)"
for manifest in "${manifests[@]}"; do
  value() { python3 -c 'import json, sys; print(json.load(open(sys.argv[1], encoding="utf-8")).get(sys.argv[2], ""))' "$manifest" "$1"; }
  id="$(value id)" version="$(value version)" kind="bastion-sensor" with="$programs"
  [[ "$(value server)" != True ]] || { kind="bastion-server-sensor"; with=""; }
  [[ "$id" =~ ^[a-z][a-z0-9-]{1,31}$ && "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Ungültige Angaben in $manifest" >&2; exit 1; }
  rm -rf "$work/zip"; mkdir "$work/zip"
  cp "$manifest" "$work/zip/sensor.json"
  cp "$work/build/$name.dll" "$work/zip/sensor.dll"
  [[ -z "$with" ]] || cp "$with/programs.json" "$work/zip/programs.json"
  file="$out/$kind-$id-$version.zip"
  rm -f "$file"
  (cd "$work/zip" && zip -qX "$file" ./*.json sensor.dll)
  echo "$file"
done
