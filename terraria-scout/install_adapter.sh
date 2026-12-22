#!/usr/bin/env bash
# Builds the hook adapter (interphooks) against tModLoader's own MonoMod and makes tModLoader's
# Main call it first. The adapter goes next to tModLoader.dll and into its deps.json, where the
# runtime finds it at startup.
# Usage: install_adapter.sh <work dir with tmlpatch/> <tModLoader dir>
set -euo pipefail
W="$1"; TML="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"
CORE=$(find "$TML/Libraries" -name MonoMod.Core.dll -path '*lib*' | sort -V | tail -1)
UTILS=$(find "$TML/Libraries" -name MonoMod.Utils.dll -path '*lib*' | sort -V | tail -1)
echo "MonoMod.Core: $CORE"; echo "MonoMod.Utils: $UTILS"
dotnet build "$HERE/interphooks/interphooks.csproj" -c Release -o "$W/interphooks" --nologo -v q \
    -p:MonoModCore="$CORE" -p:MonoModUtils="$UTILS"
cp "$W/interphooks/interphooks.dll" "$TML/"
python3 "$HERE/add_to_deps.py" "$TML/tModLoader.deps.json" interphooks
dotnet "$W/tmlpatch/tmlpatch.dll" "$TML/tModLoader.dll" "$W/tModLoader.patched.dll" \
    "call:Terraria.MonoLaunch::Main=$W/interphooks/interphooks.dll|StartupHook::Initialize"
mv "$W/tModLoader.patched.dll" "$TML/tModLoader.dll"
