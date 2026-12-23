#!/usr/bin/env bash
# Builds the project's patched Mono (mono/patch-mono.ps1 + patch_mono_terraria.py) for iPhones or
# for the iPhone simulator on Apple Silicon: the runtime as static libraries (lib/) and the
# compiler that precompiles .NET code for it (cross/mono-aot-cross). Needs macOS with Xcode.
# Like mono/build-mono.sh, which builds the Stardew app's Mono and stays as it is.
# Usage: build_mono_ios.sh <ios|iossimulator> <output dir>
set -euo pipefail
OS="$1"
OUT="$(mkdir -p "$2" && cd "$2" && pwd)"
TAG="${DOTNET_RUNTIME_TAG:-v9.0.22}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SRC="$ROOT/work/runtime-$OS"
for attempt in 1 2 3 4; do
    rm -rf "$SRC"
    git clone --quiet --depth 1 --branch "$TAG" https://github.com/dotnet/runtime.git "$SRC" && break
    sleep 20
done
pwsh -NoProfile -File "$ROOT/mono/patch-mono.ps1" -RuntimeRoot "$SRC"
python3 "$ROOT/terraria-scout/patch_mono_terraria.py" "$SRC"
export CMAKE_POLICY_VERSION_MINIMUM=3.5
(cd "$SRC" && ./build.sh mono.runtime -os "$OS" -arch arm64 -c Release \
    /p:MonoEnableLLVM=false /p:MonoAOTEnableLLVM=false)
BIN="$SRC/artifacts/bin/mono/$OS.arm64.Release"
OBJ="$SRC/artifacts/obj/mono/$OS.arm64.Release"
LIB="$BIN/libmonosgen-2.0.a"; [ -f "$LIB" ] || LIB="$OBJ/out/lib/libmonosgen-2.0.a"
CROSS="$BIN/cross/$OS-arm64/mono-aot-cross"; [ -f "$CROSS" ] || CROSS="$OBJ/cross/out/bin/mono-aot-cross"
mkdir -p "$OUT/lib" "$OUT/cross"
cp "$(dirname "$LIB")"/*.a "$OUT/lib/"
cp "$CROSS" "$OUT/cross/mono-aot-cross" || find "$BIN" "$OBJ" -name 'mono-aot-cross*'
echo "$TAG + mono/patch-mono.ps1 + patch_mono_terraria.py ($OS)" > "$OUT/SOURCE.txt"
ls -la "$OUT/lib" "$OUT/cross"
