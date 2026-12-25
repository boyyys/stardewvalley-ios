#!/usr/bin/env bash
# Gets what the last client test with mods wrote down about the changes Calamity makes to the
# game's methods (terraria-scout/interphooks/Baked.cs), for the kit.
# Usage: get_edits.sh <folder>
set -euo pipefail
RUN=$(gh api "repos/$GITHUB_REPOSITORY/actions/artifacts?name=mod-edits&per_page=1" -q '.artifacts[0].workflow_run.id')
[ -n "$RUN" ] && [ "$RUN" != null ] || { echo "no client test has written them down yet: run what=client-mods first"; exit 1; }
rm -rf "$1"; gh run download "$RUN" -R "$GITHUB_REPOSITORY" -n mod-edits -D "$1"
echo "from run $RUN:"; ls -la "$1"
