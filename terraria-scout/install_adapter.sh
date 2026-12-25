#!/usr/bin/env bash
# Builds the hook adapter (interphooks) against tModLoader's own MonoMod and makes tModLoader's
# Main call it first. The adapter goes next to tModLoader.dll and into its deps.json, where the
# runtime finds it at startup.
# With "record", only what is needed on normal .NET to write down what mods change in the game's
# methods (HOOKS_RECORD=<folder>, interphooks/Baked.cs).
# Usage: install_adapter.sh <work dir with tmlpatch/> <tModLoader dir> [record]
set -euo pipefail
W="$1"; TML="$2"
HERE="$(cd "$(dirname "$0")" && pwd)"
CORE=$(find "$TML/Libraries" -name MonoMod.Core.dll -path '*lib*' | sort -V | tail -1)
UTILS=$(find "$TML/Libraries" -name MonoMod.Utils.dll -path '*lib*' | sort -V | tail -1)
DETOUR=$(find "$TML/Libraries" -name MonoMod.RuntimeDetour.dll -path '*lib*' | sort -V | tail -1)
CECIL=$(find "$TML/Libraries" -name Mono.Cecil.dll -path '*lib*' | sort -V | tail -1)
[ -f "$DETOUR.orig" ] && mv "$DETOUR.orig" "$DETOUR"       # from an earlier "record"
echo "MonoMod.Core: $CORE"; echo "MonoMod.Utils: $UTILS"; echo "MonoMod.RuntimeDetour: $DETOUR"; echo "Mono.Cecil: $CECIL"
dotnet build "$HERE/interphooks/interphooks.csproj" -c Release -o "$W/interphooks" --nologo -v q \
    -p:MonoModCore="$CORE" -p:MonoModUtils="$UTILS" -p:MonoModDetour="$DETOUR" -p:Cecil="$CECIL"
cp "$W/interphooks/interphooks.dll" "$TML/"
python3 "$HERE/add_to_deps.py" "$TML/tModLoader.deps.json" interphooks
COPIES="copies:MonoMod.RuntimeDetour.DetourManager/ManagedDetourState::UpdateEndOfChain=$W/interphooks/interphooks.dll|Baked::Generate"
if [ "${3:-}" = record ]; then
    cp "$DETOUR" "$DETOUR.orig"
    dotnet "$W/tmlpatch/tmlpatch.dll" "$DETOUR.orig" "$DETOUR" "$COPIES"
    exit
fi
dotnet "$W/tmlpatch/tmlpatch.dll" "$TML/tModLoader.dll" "$W/tModLoader.patched.dll" \
    "call:Terraria.MonoLaunch::Main=$W/interphooks/interphooks.dll|StartupHook::Initialize" \
    "call:Terraria.Main::DoUpdate=$W/interphooks/interphooks.dll|FastHooks::Refresh"
# What is needed for the short way through hooks and for precompiled copies of edited methods.
dotnet "$W/tmlpatch/tmlpatch.dll" "$DETOUR" "$W/detour.dll" "$COPIES"
mv "$W/detour.dll" "$DETOUR"
dotnet "$W/tmlpatch/tmlpatch.dll" "$UTILS" "$W/utils.dll" "public:MonoMod.Utils.FastDelegateInvokers" "nohash:MonoMod.Utils.DynamicReferenceManager::GetCell"
mv "$W/utils.dll" "$UTILS"
mv "$W/tModLoader.patched.dll" "$TML/tModLoader.dll"
