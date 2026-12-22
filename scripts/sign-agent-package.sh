#!/usr/bin/env bash
# Signiert ein Agent-Paket mit dem Schlüssel des Herausgebers und prüft die Signatur gleich wieder.
#   ./scripts/sign-agent-package.sh <bastion-agent-X.Y.Z.zip> <privater Schlüssel als PEM-Datei> [erwarteter öffentlicher Schlüssel]
# Schreibt bastion-agent-X.Y.Z.json daneben. Braucht OpenSSL 3. Schlüsselpaar anlegen: README, „Eigener Schlüssel“.
set -euo pipefail
package="$1" key="$2" expected="${3:-}"
name="$(basename "$package" .zip)" version="${name#bastion-agent-}"
[[ "$name" =~ ^bastion-agent-[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Unerwarteter Dateiname: $package" >&2; exit 1; }
inside="$(unzip -p "$package" manifest.json | sed -n 's/.*"version": "\([^"]*\)".*/\1/p')"
[[ "$inside" == "$version" ]] || { echo "Im Paket steht Version '$inside', im Dateinamen '$version'." >&2; exit 1; }

public="$(openssl pkey -in "$key" -pubout -outform DER | tail -c 32 | base64)"
if [[ -n "$expected" && "$public" != "$expected" ]]; then
  echo "Der Schlüssel passt nicht: Bastion erwartet $expected, dieser gehört zu $public." >&2; exit 1
fi
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
sha="$(sha256sum "$package" | cut -c1-64)"
printf 'bastion-agent-release:v1\n%s\n%s' "$version" "$sha" > "$work/payload"
openssl pkeyutl -sign -rawin -inkey "$key" -in "$work/payload" -out "$work/signature"
openssl pkey -in "$key" -pubout -out "$work/public.pem"
openssl pkeyutl -verify -rawin -pubin -inkey "$work/public.pem" -in "$work/payload" -sigfile "$work/signature" > /dev/null
printf '{"version": "%s", "sha256": "%s", "signature": "%s"}\n' "$version" "$sha" "$(base64 -w0 "$work/signature")" > "${package%.zip}.json"
echo "Signiert:                 ${package%.zip}.json"
echo "SHA-256:                  $sha"
echo "Öffentlicher Schlüssel:   $public"
