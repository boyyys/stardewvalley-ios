#!/usr/bin/env bash
# Builds the project's patched Mono (mono/patch-mono.ps1: interpreter method redirect etc.) as
# desktop Mono for the machine this runs on (Intel macOS, Intel or ARM Linux), plus its AOT
# compiler, for the Terraria tests, with their own changes on top (patch_mono_terraria.py).
# Usage: build_mono_desktop.sh <output dir>
set -euo pipefail
OUT="$(mkdir -p "$1" && cd "$1" && pwd)"
TAG="${DOTNET_RUNTIME_TAG:-v9.0.22}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
case "$(uname -s)" in Darwin) OS=osx; EXT=dylib ;; *) OS=linux; EXT=so ;; esac
case "$(uname -m)" in aarch64|arm64) ARCH=arm64 ;; *) ARCH=x64 ;; esac
SRC="$ROOT/work/runtime-$OS-$ARCH"

for attempt in 1 2 3 4; do
    rm -rf "$SRC"
    git clone --quiet --depth 1 --branch "$TAG" https://github.com/dotnet/runtime.git "$SRC" && break
    echo "clone attempt $attempt failed; retrying"
    sleep 20
done
[ -d "$SRC/src/mono" ]
pwsh -NoProfile -File "$ROOT/mono/patch-mono.ps1" -RuntimeRoot "$SRC"
python3 "$ROOT/terraria-scout/patch_mono_terraria.py" "$SRC"

if [ "$OS" = linux ]; then
    sudo apt-get update -qq >/dev/null
    sudo apt-get install -y -qq clang lld llvm cmake ninja-build build-essential python3 zlib1g-dev \
        libkrb5-dev liblttng-ust-dev libssl-dev libicu-dev >/dev/null
fi
export CMAKE_POLICY_VERSION_MINIMUM=3.5
(cd "$SRC" && ./build.sh mono.runtime+mono.corelib -os $OS -arch $ARCH -c Release \
    /p:MonoEnableLLVM=false /p:MonoAOTEnableLLVM=false)

A="$SRC/artifacts"
B="$A/bin/mono/$OS.$ARCH.Release"
O="$A/obj/mono/$OS.$ARCH.Release"
echo "--- outputs"
find "$B" "$O/out" "$O/cross" -maxdepth 4 \( -name "libcoreclr.$EXT" -o -name "libmonosgen-2.0.$EXT" \
    -o -name 'mono-aot-cross' -o -name 'mono-sgen' -o -name 'System.Private.CoreLib.dll' \) 2>/dev/null || true

pick() { for f in "$@"; do [ -f "$f" ] && { echo "$f"; return; }; done; echo "missing: $*" >&2; return 1; }
cp "$(pick "$B/libcoreclr.$EXT" "$O/out/lib/libcoreclr.$EXT" "$B/libmonosgen-2.0.$EXT")" "$OUT/libcoreclr.$EXT"
cp "$(pick "$B/System.Private.CoreLib.dll" "$B/IL/System.Private.CoreLib.dll" \
    "$A/bin/System.Private.CoreLib/Release/System.Private.CoreLib.dll")" "$OUT/System.Private.CoreLib.dll"
# The AOT compiler: a separate one where the build makes one, else the plain Mono program.
CROSS="$(pick "$B/cross/$OS-$ARCH/mono-aot-cross" "$O/cross/out/bin/mono-aot-cross" "$B/cross/mono-aot-cross" \
    "$B/mono-sgen" "$O/out/bin/mono-sgen" || true)"
if [ -n "$CROSS" ]; then
    mkdir -p "$OUT/cross"
    cp "$CROSS" "$OUT/cross/mono-aot-cross"
    # The cross compiler may come with libraries of its own next to it.
    cp "$(dirname "$CROSS")"/*."$EXT" "$OUT/cross/" 2>/dev/null || true
fi
echo "$TAG + mono/patch-mono.ps1 + patch_mono_terraria.py" > "$OUT/SOURCE.txt"
ls -la "$OUT" "$OUT/cross" 2>/dev/null || true
