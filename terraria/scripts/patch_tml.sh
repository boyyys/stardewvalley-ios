#!/usr/bin/env bash
# Prepares tModLoader for the iPhone's way of running .NET (patched Mono, precompiled code +
# interpreter, no code made at run time). Same edits as the "Mono runs" step of
# terraria-scout2.yml, plus the hook adapter; see terraria/PLAN.md for the reasons.
# Usage: patch_tml.sh <work dir with tml/ and tmlpatch/> <framework dir with System.Private.CoreLib.dll>
set -euo pipefail
W="$1"; FW="$2"; TML="$W/tml"
HERE="$(cd "$(dirname "$0")" && pwd)"
patch() { local dll="$1"; shift; dotnet "$W/tmlpatch/tmlpatch.dll" "$dll" "$W/patched.dll" "$@"; mv "$W/patched.dll" "$dll"; }
patch "$TML/tModLoader.dll" \
    "Terraria.ModLoader.Engine.LoggingHooks::Init" \
    "nohook:Terraria.ModLoader.Core.AssemblyManager/AssemblyRedirects::.cctor" \
    "done:Terraria.ModLoader.ModContent::JITModsAsync"
patch "$FW/System.Private.CoreLib.dll" \
    "forward:System.Runtime.Loader.AssemblyLoadContext::ValidateAssemblyNameWithSimpleName=System.Runtime.Loader.AssemblyLoadContext::GetRuntimeAssembly"
patch "$(find "$TML/Libraries" -name MonoMod.Core.dll -path '*lib*' | sort -V | tail -1)" \
    "str:MonoMod.Core.Platforms.Runtimes.MonoRuntime::.cctor=mhandle|_mhandle"
bash "$HERE/../../terraria-scout/install_adapter.sh" "$W" "$TML"
