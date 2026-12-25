#!/usr/bin/env bash
# Prüft, ob nach der letzten Änderung der Agent-Version noch am Agent gearbeitet wurde. Ohne neue Version
# bekämen die Geräte solche Änderungen nie. Braucht die ganze Git-Historie und prüft auch noch nicht
# eingecheckte Änderungen. Ausgabe: AGENT_VERSION=<x> (für $GITHUB_ENV).
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
version=$(sed -n 's:.*<AgentVersion>\(.*\)</AgentVersion>.*:\1:p' AgentVersion.props | head -n1)
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "<AgentVersion> in AgentVersion.props ist ungültig: '$version'" >&2; exit 1; }

# Letzter Commit, der die Nummer selbst geändert hat; Kommentare in der Datei zählen nicht.
base=$(git log -1 --format=%H -G'<AgentVersion>' -- AgentVersion.props)
if [[ -n "$base" ]]; then
  old=$(git show "$base:AgentVersion.props" | sed -n 's:.*<AgentVersion>\(.*\)</AgentVersion>.*:\1:p' | head -n1)
  if [[ "$old" == "$version" ]]; then
    # Die Go-Tests liegen neben dem Code, stecken aber nicht im Agent.
    parts=(src/Bastion.Agent src/Bastion.Agent.Go packaging ':(exclude,glob)src/Bastion.Agent.Go/**/*_test.go')
    changed=$( (git diff --name-only "$base" -- "${parts[@]}"; git ls-files --others --exclude-standard -- "${parts[@]}") | sort -u)
    if [[ -n "$changed" ]]; then
      echo "Am Agent hat sich seit Version $version etwas geändert, bitte <AgentVersion> in AgentVersion.props anheben:" >&2
      echo "$changed" >&2
      exit 1
    fi
    git diff --quiet "$base" -- src/Bastion.Shared || echo "Hinweis: src/Bastion.Shared hat sich seit Agent $version geändert. Nutzt der Agent den Code, <AgentVersion> anheben." >&2
  fi
fi
echo "AGENT_VERSION=$version"
