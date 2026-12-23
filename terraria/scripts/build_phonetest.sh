#!/usr/bin/env bash
# Builds the phone test's .NET part into <work dir>/phonetest (the pretend mod under mods/) and
# makes MonoMod ready for iPhones. Used for both the desktop run and the app.
# Usage: build_phonetest.sh <work dir>
set -euo pipefail
W="$(mkdir -p "$1" && cd "$1" && pwd)"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
dotnet build "$ROOT/terraria-scout/tmlpatch/tmlpatch.csproj" -c Release -o "$W/tmlpatch" --nologo -v q
dotnet build "$ROOT/terraria/phonetest/PhoneTest/PhoneTest.csproj" -c Release -o "$W/phonetest" --nologo -v q
dotnet build "$ROOT/terraria/phonetest/MiniMod/MiniMod.csproj" -c Release -o "$W/minimod" --nologo -v q
mkdir -p "$W/phonetest/mods"
cp "$W/minimod/MiniMod.dll" "$W/phonetest/mods/"
bash "$ROOT/terraria/scripts/patch_monomod.sh" "$W/tmlpatch/tmlpatch.dll" "$W/phonetest/MonoMod.Core.dll"
ls -la "$W/phonetest"
