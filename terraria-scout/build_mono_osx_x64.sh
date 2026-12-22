#!/usr/bin/env bash
# Builds the project's patched Mono (mono/patch-mono.ps1: interpreter method redirect etc.) as
# desktop Mono for Intel macOS, plus its AOT compiler, for the Terraria tests. Also gives the
# interpreter a 16 MB stack instead of 1 MB: Terraria's world generator recurses deeply
# (WorldGen.nextCount) and overflowed the stock interpreter stack.
# Usage: build_mono_osx_x64.sh <output dir>
set -euo pipefail
OUT="$(mkdir -p "$1" && cd "$1" && pwd)"
TAG="${DOTNET_RUNTIME_TAG:-v9.0.22}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/work/runtime-osx-x64"

for attempt in 1 2 3 4; do
    rm -rf "$SRC"
    git clone --quiet --depth 1 --branch "$TAG" https://github.com/dotnet/runtime.git "$SRC" && break
    echo "clone attempt $attempt failed; retrying"
    sleep 20
done
[ -d "$SRC/src/mono" ]
pwsh -NoProfile -File "$ROOT/mono/patch-mono.ps1" -RuntimeRoot "$SRC"

H="$SRC/src/mono/mono/mini/interp/interp-internals.h"
grep -q '#define INTERP_STACK_SIZE (1024\*1024)' "$H"
sed -i '' 's/#define INTERP_STACK_SIZE (1024\*1024)/#define INTERP_STACK_SIZE (16*1024*1024)/' "$H"
grep -n "INTERP_STACK_SIZE" "$H"

export CMAKE_POLICY_VERSION_MINIMUM=3.5
(cd "$SRC" && ./build.sh mono.runtime+mono.corelib -os osx -arch x64 -c Release \
    /p:MonoEnableLLVM=false /p:MonoAOTEnableLLVM=false)

A="$SRC/artifacts"
echo "--- outputs"
find "$A/bin/mono/osx.x64.Release" "$A/obj/mono/osx.x64.Release/out" "$A/obj/mono/osx.x64.Release/cross" \
    -maxdepth 4 \( -name 'libcoreclr.dylib' -o -name 'libmonosgen-2.0.dylib' -o -name 'mono-aot-cross' \
    -o -name 'System.Private.CoreLib.dll' \) 2>/dev/null || true

pick() { for f in "$@"; do [ -f "$f" ] && { echo "$f"; return; }; done; echo "missing: $*" >&2; return 1; }
B="$A/bin/mono/osx.x64.Release"
O="$A/obj/mono/osx.x64.Release"
cp "$(pick "$B/libcoreclr.dylib" "$O/out/lib/libcoreclr.dylib" "$B/libmonosgen-2.0.dylib")" "$OUT/libcoreclr.dylib"
cp "$(pick "$B/System.Private.CoreLib.dll" "$B/IL/System.Private.CoreLib.dll" \
    "$A/bin/System.Private.CoreLib/Release/System.Private.CoreLib.dll")" "$OUT/System.Private.CoreLib.dll"
CROSS="$(pick "$B/cross/osx-x64/mono-aot-cross" "$O/cross/out/bin/mono-aot-cross" "$B/cross/mono-aot-cross" || true)"
if [ -n "$CROSS" ]; then
    mkdir -p "$OUT/cross"
    cp "$CROSS" "$OUT/cross/mono-aot-cross"
    # The cross compiler may come with libraries of its own next to it.
    cp "$(dirname "$CROSS")"/*.dylib "$OUT/cross/" 2>/dev/null || true
fi
echo "$TAG + mono/patch-mono.ps1 + 16 MB interpreter stack" > "$OUT/SOURCE.txt"
ls -la "$OUT" "$OUT/cross" 2>/dev/null || true
