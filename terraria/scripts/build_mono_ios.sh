#!/usr/bin/env bash
# Builds the project's patched Mono (mono/patch-mono.ps1 + patch_mono_terraria.py) for iPhones or
# for the iPhone simulator: the runtime as static libraries (lib/) and the
# compiler that precompiles .NET code for it (cross/mono-aot-cross). Needs macOS with Xcode.
# Like mono/build-mono.sh, which builds the Stardew app's Mono and stays as it is.
# Usage: build_mono_ios.sh <ios|iossimulator> <arm64|x64> <output dir>
set -euo pipefail
OS="$1"; ARCH="$2"
OUT="$(mkdir -p "$3" && cd "$3" && pwd)"
TAG="${DOTNET_RUNTIME_TAG:-v9.0.22}"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
SRC="$ROOT/work/runtime-$OS-$ARCH"
for attempt in 1 2 3 4; do
    rm -rf "$SRC"
    git clone --quiet --depth 1 --branch "$TAG" https://github.com/dotnet/runtime.git "$SRC" && break
    sleep 20
done
pwsh -NoProfile -File "$ROOT/mono/patch-mono.ps1" -RuntimeRoot "$SRC"
python3 "$ROOT/terraria-scout/patch_mono_terraria.py" "$SRC"
export CMAKE_POLICY_VERSION_MINIMUM=3.5
(cd "$SRC" && ./build.sh mono.runtime -os "$OS" -arch $ARCH -c Release \
    /p:MonoEnableLLVM=false /p:MonoAOTEnableLLVM=false)
BIN="$SRC/artifacts/bin/mono/$OS.$ARCH.Release"
OBJ="$SRC/artifacts/obj/mono/$OS.$ARCH.Release"
LIB="$BIN/libmonosgen-2.0.a"; [ -f "$LIB" ] || LIB="$OBJ/out/lib/libmonosgen-2.0.a"
CROSS="$BIN/cross/$OS-$ARCH/mono-aot-cross"; [ -f "$CROSS" ] || CROSS="$OBJ/cross/out/bin/mono-aot-cross"
mkdir -p "$OUT/lib" "$OUT/cross"
cp "$(dirname "$LIB")"/*.a "$OUT/lib/"
cp "$CROSS" "$OUT/cross/mono-aot-cross" || find "$BIN" "$OBJ" -name 'mono-aot-cross*'
# The owner's Mac has an Apple chip: the same compiler again, to run there natively.
if [ "$OS" = ios ]; then
    rm -rf "$OBJ/cross" "$BIN/cross"
    (cd "$SRC" && ./build.sh mono.runtime -os "$OS" -arch $ARCH -c Release /p:MonoEnableLLVM=false \
        /p:MonoAOTEnableLLVM=false /p:AotHostOS=osx /p:AotHostArchitecture=arm64)
    [ -f "$CROSS" ] || CROSS="$OBJ/cross/out/bin/mono-aot-cross"
    cp "$CROSS" "$OUT/cross/mono-aot-cross-apple-silicon"
    file "$OUT"/cross/*
fi
echo "$TAG + mono/patch-mono.ps1 + patch_mono_terraria.py ($OS $ARCH)" > "$OUT/SOURCE.txt"
ls -la "$OUT/lib" "$OUT/cross"
