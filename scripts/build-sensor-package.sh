#!/usr/bin/env bash
# Baut einen Sensor und legt das unsignierte Paket ab (ZIP mit sensor.json und sensor.dll, für alle Systeme dasselbe).
#   ./scripts/build-sensor-package.sh <src/Bastion.Sensors.Name> <Zielordner>
# Danach signieren mit sign-sensor-package.sh.
set -euo pipefail
project="${1%/}" out="$2" name="$(basename "${1%/}")"
[[ "$name" =~ ^Bastion\.Sensors\.[A-Za-z0-9]+$ && -f "$project/sensor.json" ]] || { echo "Das ist kein Sensor: $project" >&2; exit 1; }
value() { python3 -c 'import json, sys; print(json.load(open(sys.argv[1], encoding="utf-8"))[sys.argv[2]])' "$project/sensor.json" "$1"; }
id="$(value id)" version="$(value version)"
[[ "$id" =~ ^[a-z][a-z0-9-]{1,31}$ && "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Ungültige Angaben in $project/sensor.json" >&2; exit 1; }
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
dotnet build "$project/$name.csproj" -c Release -o "$work/build" --nologo -v quiet
mkdir "$work/zip"
cp "$project/sensor.json" "$work/zip/sensor.json"
cp "$work/build/$name.dll" "$work/zip/sensor.dll"
mkdir -p "$out"; out="$(cd "$out" && pwd)"
rm -f "$out/bastion-sensor-$id-$version.zip"
(cd "$work/zip" && zip -qX "$out/bastion-sensor-$id-$version.zip" sensor.json sensor.dll)
echo "$out/bastion-sensor-$id-$version.zip"
