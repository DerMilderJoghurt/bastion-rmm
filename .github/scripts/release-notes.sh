#!/usr/bin/env bash
# Gibt den Abschnitt "## [<Version>]" aus einer Changelog-Datei aus (ohne Überschrift).
# Aufruf: release-notes.sh <Version> <Datei>. Leer, wenn es den Abschnitt nicht gibt.
set -euo pipefail
awk -v v="$1" '
  /^## \[/ { if (found) exit; found = index($0, "## [" v "]") == 1; next }
  found
' "$2" | sed -e '/./,$!d' | sed -e :a -e '/^\n*$/{$d;N;ba' -e '}'
