#!/usr/bin/env bash
# Baut das Agent-Paket zum Hochladen unter „Einstellungen → Agent-Version“, ohne ein neues Server-Image.
#   ./scripts/build-agent-package.sh [--notes "Text"] [--rids "win-x64 linux-x64"] [Zielordner]
# Braucht das .NET SDK, Go und zip. Ohne SDK geht es über Docker:
#   docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 bash -c "apt-get update -q && apt-get install -yq zip golang-go && ./scripts/build-agent-package.sh"
# Die Version kommt aus AgentVersion.props und muss höher sein als die bisherige.
set -euo pipefail
cd "$(dirname "$0")/.."
notes="" rids="win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64" target="out"
# Der kleine Agent in Go für OPNsense, NAS und Router. Die Liste steht in seinem build.sh.
rids="$rids $(sed -n 's/^\(go-[a-z0-9-]*\) .*/\1/p' src/Bastion.Agent.Go/build.sh | tr '\n' ' ')"
while [ $# -gt 0 ]; do
  case "$1" in
    --notes) notes="$2"; shift 2 ;;
    --rids) rids="$2"; shift 2 ;;
    *) target="$1"; shift ;;
  esac
done
prop() { sed -n "s:.*<$1>\(.*\)</$1>.*:\1:p" AgentVersion.props; }
version="$(prop AgentVersion)" min_server="$(prop AgentMinServer)"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
mkdir -p "$work/bundle" "$target"
target="$(cd "$target" && pwd)"

go_rids="$(printf '%s\n' $rids | grep '^go-' || true)"
if [ -n "$go_rids" ]; then
  command -v go > /dev/null || { echo "Für den kleinen Agent fehlt Go. Ohne ihn geht es mit --rids \"win-x64 ... osx-arm64\"." >&2; exit 1; }
  echo "Baue den kleinen Agent $version"
  src/Bastion.Agent.Go/build.sh "$version" "$work/bundle" $go_rids
fi

files=""
for rid in $rids; do
  case "$rid" in
    go-*)
      name="bastion-agent-$rid.tar.gz"
      [ -f "$work/bundle/$name" ] || { echo "Unbekannte Plattform: $rid" >&2; exit 1; }
      files="$files${files:+, }\"$rid\": \"$(sha256sum "$work/bundle/$name" | cut -c1-64)\""
      continue ;;
  esac
  echo "Baue Agent $version für $rid"
  out="$work/$rid"
  dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r "$rid" -o "$out" -v quiet --nologo
  case "$rid" in
    win-*)   name="bastion-agent-$rid.zip"; cp packaging/windows/* "$out/"; (cd "$out" && zip -qr "$work/bundle/$name" .) ;;
    linux-*) name="bastion-agent-$rid.tar.gz"; cp packaging/linux/* packaging/unix/* "$out/" ;;
    osx-*)   name="bastion-agent-$rid.tar.gz"; cp packaging/macos/* packaging/unix/* "$out/" ;;
    *) echo "Unbekannte Plattform: $rid" >&2; exit 1 ;;
  esac
  case "$rid" in
    win-*) ;;
    *) chmod 0755 "$out/bastion-agent" "$out"/*.sh; tar -czf "$work/bundle/$name" -C "$out" --owner=0 --group=0 . ;;
  esac
  hash="$(sha256sum "$work/bundle/$name" | cut -c1-64)"
  files="$files${files:+, }\"$rid\": \"$hash\""
done

escape() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | sed -e ':a' -e 'N' -e '$!ba' -e 's/\n/\\n/g'; }
printf '{"format": 1, "kind": "agent", "version": "%s", "minServer": "%s", "notes": "%s", "files": {%s}}\n' \
  "$version" "$min_server" "$(escape "$notes")" "$files" > "$work/bundle/manifest.json"
result="$target/bastion-agent-$version.zip"
rm -f "$result"
(cd "$work/bundle" && zip -q0 "$result" manifest.json bastion-agent-*)
echo
echo "Paket:     $result"
echo "SHA-256:   $(sha256sum "$result" | cut -c1-64)"
