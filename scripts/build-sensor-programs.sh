#!/usr/bin/env bash
# Baut das Programm, mit dem ein Agent ohne .NET (Linux, Mac, NAS, FreeBSD) einen Sensor einzeln nachlädt, für alle Systeme.
#   ./scripts/build-sensor-programs.sh <Zielordner>
# Legt je System bastion-sensor-program-<System>-<Prüfsumme>.gz ab, dazu programs.json mit Größen und Prüfsummen für build-sensor-package.sh. In jedem
# Programm stecken alle Sensoren aus unix/checks, der Agent startet es mit dem, den er braucht. Gleicher Code ergibt dieselben Dateien.
set -euo pipefail
mkdir -p "$1"; out="$(cd "$1" && pwd)"
cd "$(dirname "$0")/../src/Bastion.Agent.Go"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
# Die Systeme und ihre kleinste Ausstattung stehen in build.sh. Kleiner und vollständiger Agent nutzen dasselbe Programm.
sed -n "/^platforms='/,/^'/p" build.sh | awk 'NF == 4 && !seen[$2 "-" $3]++ { print $2, $3, $4 }' > "$work/platforms"
[[ "$(wc -l < "$work/platforms")" -ge 15 ]] || { echo "In build.sh fehlen Systeme." >&2; exit 1; }
while read -r os arch extra; do
  env CGO_ENABLED=0 GOOS="$os" GOARCH="$arch" "$extra" go build -trimpath -buildvcs=false -ldflags "-s -w -buildid=" -o "$work/$os-$arch" ./sensor
  gzip -9nc "$work/$os-$arch" > "$work/$os-$arch.gz"
  file="$(sha256sum < "$work/$os-$arch.gz" | cut -c1-64)" program="$(sha256sum < "$work/$os-$arch" | cut -c1-64)"
  mv "$work/$os-$arch.gz" "$out/bastion-sensor-program-$os-$arch-${file:0:16}.gz"
  echo "$os-$arch $file $(stat -c %s "$out/bastion-sensor-program-$os-$arch-${file:0:16}.gz") $program $(stat -c %s "$work/$os-$arch")"
done < "$work/platforms" | tee "$work/list"
python3 - "$work/list" "$out/programs.json" <<'PY'
import json, sys
rows = [line.split() for line in open(sys.argv[1])]
with open(sys.argv[2], "w") as target:
    json.dump({name: {"file": file, "bytes": int(size), "sha256": program, "size": int(full)} for name, file, size, program, full in sorted(rows)}, target, indent=1)
PY
