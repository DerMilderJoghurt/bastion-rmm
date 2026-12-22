#!/usr/bin/env bash
# Bestimmt die Version des Servers für diesen Lauf und ob daraus ein Release wird.
# Ausgabe: VERSION=<x> und RELEASE=true|false (für $GITHUB_ENV oder $GITHUB_OUTPUT).
#
# - Tag vX.Y.Z(-suffix) gepusht:       VERSION aus dem Tag, RELEASE=true
# - Push auf main, <Version> aus Bastion.Server.csproj hat noch keinen Tag:
#                                      VERSION=<Version>, RELEASE=true (Tag entsteht beim Release)
# - sonst:                             VERSION=<Version>-ci.<Laufnummer>, RELEASE=false
set -euo pipefail
semver='[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?'
ref="${GITHUB_REF:-}"

if [[ "$ref" =~ ^refs/tags/v($semver)$ ]]; then
  echo "VERSION=${BASH_REMATCH[1]}"
  echo "RELEASE=true"
  exit 0
elif [[ "$ref" == refs/tags/* ]]; then
  echo "Tag '${ref#refs/tags/}' ist keine gültige Version (erwartet vX.Y.Z)" >&2
  exit 1
fi

base=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' src/Bastion.Server/Bastion.Server.csproj | head -n1)
if [[ ! "$base" =~ ^$semver$ ]]; then
  echo "<Version> in Bastion.Server.csproj fehlt oder ist ungültig: '$base'" >&2
  exit 1
fi

if [[ "$ref" == refs/heads/main && "${GITHUB_EVENT_NAME:-}" == push ]] \
   && [[ -z "$(git ls-remote --tags origin "refs/tags/v$base")" ]]; then
  echo "VERSION=$base"
  echo "RELEASE=true"
else
  echo "VERSION=$base-ci.${GITHUB_RUN_NUMBER:-0}"
  echo "RELEASE=false"
fi
