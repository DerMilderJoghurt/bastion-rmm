#!/usr/bin/env bash
# Signiert einen Sensor mit dem Schlüssel des Herausgebers und prüft die Signatur gleich wieder.
#   ./scripts/sign-sensor-package.sh <bastion-sensor-name-X.Y.Z.zip> <privater Schlüssel als PEM-Datei> [erwarteter öffentlicher Schlüssel]
# Schreibt bastion-sensor-name-X.Y.Z.bastion-sensor daneben. So nimmt Bastion die Datei an, von GitHub oder hochgeladen. Braucht OpenSSL 3.
set -euo pipefail
package="$1" key="$2" expected="${3:-}"
name="$(basename "$package" .zip)"
[[ "$name" =~ ^bastion-(server-)?sensor-[a-z][a-z0-9-]*-[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "Unerwarteter Dateiname: $package" >&2; exit 1; }
public="$(openssl pkey -in "$key" -pubout -outform DER | tail -c 32 | base64)"
if [[ -n "$expected" && "$public" != "$expected" ]]; then
  echo "Der Schlüssel passt nicht: Bastion erwartet $expected, dieser gehört zu $public." >&2; exit 1
fi
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
sha="$(sha256sum "$package" | cut -c1-64)"
printf 'bastion-sensor:v1\n%s' "$sha" > "$work/payload"
openssl pkeyutl -sign -rawin -inkey "$key" -in "$work/payload" -out "$work/signature"
openssl pkey -in "$key" -pubout -out "$work/public.pem"
openssl pkeyutl -verify -rawin -pubin -inkey "$work/public.pem" -in "$work/payload" -sigfile "$work/signature" > /dev/null
{ printf 'BASTION-SENSOR 1\n%s\n' "$(base64 -w0 "$work/signature")"; cat "$package"; } > "${package%.zip}.bastion-sensor"
echo "Signiert:                 ${package%.zip}.bastion-sensor"
echo "SHA-256:                  $sha"
echo "Öffentlicher Schlüssel:   $public"
