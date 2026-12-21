#!/usr/bin/env bash
# Gibt VERSION=<x> aus. Bei einem Tag vX.Y.Z(-suffix) die Tag-Version,
# sonst eine CI-Vorabversion auf Basis der Version aus Directory.Build.props.
set -euo pipefail
if [[ "${GITHUB_REF:-}" =~ ^refs/tags/v([0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?)$ ]]; then
  echo "VERSION=${BASH_REMATCH[1]}"
elif [[ "${GITHUB_REF:-}" == refs/tags/* ]]; then
  echo "Tag '${GITHUB_REF#refs/tags/}' ist keine gültige Version (erwartet vX.Y.Z)" >&2
  exit 1
else
  base=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -n1)
  echo "VERSION=${base:-0.0.0}-ci.${GITHUB_RUN_NUMBER:-0}"
fi
