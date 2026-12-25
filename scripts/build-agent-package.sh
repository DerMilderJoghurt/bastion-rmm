#!/usr/bin/env bash
# Baut das Agent-Paket zum Hochladen unter „Einstellungen → Agent-Version“, ohne ein neues Server-Image.
#   ./scripts/build-agent-package.sh [--notes "Text"] [--rids "win-x64 linux-x64"] [Zielordner]
# Braucht das .NET SDK, Go und zip. Ohne SDK geht es über Docker:
#   docker run --rm -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 bash -c "apt-get update -q && apt-get install -yq zip golang-go && ./scripts/build-agent-package.sh"
# Die Version kommt aus AgentVersion.props und muss höher sein als die bisherige.
set -euo pipefail
cd "$(dirname "$0")/.."
# win-… ist der Agent in .NET, screen-… sein Bildschirmteil für Linux und macOS. Alles andere ist der Agent in Go, die Liste steht in seinem build.sh.
notes="" rids="win-x64 win-arm64 screen-linux-x64 screen-linux-arm64 screen-osx-x64 screen-osx-arm64" target="out"
rids="$rids $(sed -n 's/^\([a-z]*-[a-z0-9-]*\) \(linux\|freebsd\|darwin\) .*/\1/p' src/Bastion.Agent.Go/build.sh | tr '\n' ' ')"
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

go_rids="$(printf '%s\n' $rids | grep -Ev '^(win|screen)-' || true)"
if [ -n "$go_rids" ]; then
  command -v go > /dev/null || { echo "Für Linux, macOS und den kleinen Agent fehlt Go." >&2; exit 1; }
  echo "Baue Agent $version in Go"
  src/Bastion.Agent.Go/build.sh "$version" "$work/bundle" $go_rids
fi

files=""
for rid in $rids; do
  case "$rid" in
    win-*|screen-*)
      name="bastion-agent-$rid.zip" out="$work/$rid"
      echo "Baue Agent $version für $rid"
      dotnet publish src/Bastion.Agent/Bastion.Agent.csproj -c Release -r "${rid#screen-}" -o "$out" -v quiet --nologo
      case "$rid" in
        win-*) cp packaging/windows/* "$out/"; (cd "$out" && zip -qr "$work/bundle/$name" .) ;;
        *)     chmod 0755 "$out/bastion-agent"; (cd "$out" && zip -q "$work/bundle/$name" bastion-agent) ;;
      esac ;;
    *) name="bastion-agent-$rid.tar.gz" ;;
  esac
  [ -f "$work/bundle/$name" ] || { echo "Unbekannte Plattform: $rid" >&2; exit 1; }
  files="$files${files:+, }\"$rid\": \"$(sha256sum "$work/bundle/$name" | cut -c1-64)\""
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
