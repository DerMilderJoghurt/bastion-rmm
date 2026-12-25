#!/usr/bin/env bash
# Signiert die Liste der geplanten Sensoren (Reiter „Vorschau“ bei „Neuer Check“) und prüft die Signatur gleich wieder.
#   ./scripts/sign-sensor-plans.sh <bastion-plans-X.Y.Z.json> <privater Schlüssel als PEM-Datei> [erwarteter öffentlicher Schlüssel]
# Schreibt bastion-plans-X.Y.Z.bastion-plans daneben. So holt Bastion die Liste von GitHub, ohne neues Image. Braucht OpenSSL 3.
set -euo pipefail
list="$1" key="$2" expected="${3:-}"
name="$(basename "$list" .json)"
[[ "$name" =~ ^bastion-plans-[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Unerwarteter Dateiname: $list" >&2; exit 1; }
public="$(openssl pkey -in "$key" -pubout -outform DER | tail -c 32 | base64)"
if [[ -n "$expected" && "$public" != "$expected" ]]; then
  echo "Der Schlüssel passt nicht: Bastion erwartet $expected, dieser gehört zu $public." >&2; exit 1
fi
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
sha="$(sha256sum "$list" | cut -c1-64)"
printf 'bastion-plans:v1\n%s' "$sha" > "$work/payload"
openssl pkeyutl -sign -rawin -inkey "$key" -in "$work/payload" -out "$work/signature"
openssl pkey -in "$key" -pubout -out "$work/public.pem"
openssl pkeyutl -verify -rawin -pubin -inkey "$work/public.pem" -in "$work/payload" -sigfile "$work/signature" > /dev/null
{ printf 'BASTION-PLANS 1\n%s\n' "$(base64 -w0 "$work/signature")"; cat "$list"; } > "${list%.json}.bastion-plans"
echo "Signiert:                 ${list%.json}.bastion-plans"
echo "SHA-256:                  $sha"
echo "Öffentlicher Schlüssel:   $public"
