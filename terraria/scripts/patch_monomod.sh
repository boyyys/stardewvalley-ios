#!/usr/bin/env bash
# Makes MonoMod.Core usable on an iPhone, together with the interphooks adapter.
# MonoMod.Core finds out about the processor and system it runs on, so that it can rewrite machine
# code. That fails on iPhones (their machine name is e.g. "iPhone18,2", which it doesn't know as
# arm64, and iOS isn't supported), and nothing of it is needed: the adapter applies hooks through
# the interpreter. So the object that holds it is left blank, and the two things RuntimeDetour
# still asks of it become trivial: a method is its own identity, and nothing is compiled.
# Usage: patch_monomod.sh <tmlpatch.dll> <MonoMod.Core.dll, changed in place>
set -euo pipefail
T="MonoMod.Core.Platforms.PlatformTriple"
dotnet "$1" "$2" "$2.new" "empty:$T::get_Current" "first:$T::GetIdentifiable" "$T::Compile"
mv "$2.new" "$2"
