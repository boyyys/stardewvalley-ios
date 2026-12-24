#!/usr/bin/env bash
# Builds FNA's native libraries as static iOS (or iPhone simulator) libraries, for running tModLoader's
# FNA on iPhone: SDL2 (platform layer), FNA3D (graphics, OpenGL ES 3 driver), FAudio (audio)
# and Theorafile (video). FNA3D and FAudio have the version of tModLoader's FNA (23.10), so that
# every structure passed between them matches.
# Usage: terraria/scripts/build_fnalibs_ios.sh <ios|iossimulator> <arm64|x64> <output dir>
set -euo pipefail
case "$1" in ios) SDKNAME=iphoneos; MINFLAG=-miphoneos-version-min ;; iossimulator) SDKNAME=iphonesimulator; MINFLAG=-mios-simulator-version-min ;; esac
case "$2" in arm64) CPU=arm64 ;; x64) CPU=x86_64 ;; esac
OUT="$(mkdir -p "$3" && cd "$3" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
MIN_IOS="${MIN_IOS:-16.0}"
SDK="$(xcrun --sdk $SDKNAME --show-sdk-path)"
SDL_TAG="${SDL_TAG:-release-2.30.11}"
FNA_TAG="${FNA_TAG:-23.10}"
LZ4_TAG="${LZ4_TAG:-v1.10.0}"
export CMAKE_POLICY_VERSION_MINIMUM=3.5
mkdir -p "$OUT/lib" "$OUT/include/SDL2"

IOS_CMAKE=(-G Ninja -DCMAKE_SYSTEM_NAME=iOS -DCMAKE_OSX_SYSROOT="$SDK" -DCMAKE_OSX_ARCHITECTURES=$CPU
    -DCMAKE_OSX_DEPLOYMENT_TARGET="$MIN_IOS" -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF)

clone() { # <url> <tag> <dir>
    for attempt in 1 2 3; do
        rm -rf "$3"
        git clone --quiet --depth 1 --recursive --shallow-submodules --branch "$2" "$1" "$3" && return 0
        sleep 10
    done
    return 1
}

echo "::group::SDL2 $SDL_TAG"
clone https://github.com/libsdl-org/SDL.git "$SDL_TAG" "$WORK/sdl"
# SDL allows one sound output at a time on iOS, though its iOS code and iOS itself handle several.
# Terraria opens two: one for sound effects, one for its music (FAudio makes one for each).
AUDIO="$WORK/sdl/src/audio/SDL_audio.c"; ONLY='if ((open_devices[i]) && (!open_devices[i]->iscapture)) {'
[ "$(grep -cF "$ONLY" "$AUDIO")" = 1 ]
python3 - "$AUDIO" "$ONLY" <<'P'
import sys
text = open(sys.argv[1]).read()
open(sys.argv[1], "w").write(text.replace(sys.argv[2], "if (0) { /* several outputs are fine */"))
P
cmake -S "$WORK/sdl" -B "$WORK/sdl-build" "${IOS_CMAKE[@]}" -DSDL_SHARED=OFF -DSDL_STATIC=ON \
    -DSDL_TEST=OFF -DSDL_TESTS=OFF -DSDL_OPENGLES=ON -DSDL_METAL=ON
cmake --build "$WORK/sdl-build" --parallel
cp "$WORK/sdl-build/libSDL2.a" "$OUT/lib/"
cp "$WORK/sdl/include/"*.h "$OUT/include/SDL2/"
cp "$WORK/sdl-build/include-config-release/SDL2/SDL_config.h" "$OUT/include/SDL2/" 2>/dev/null ||
    cp "$WORK/sdl-build/include/SDL_config.h" "$OUT/include/SDL2/" 2>/dev/null || true
echo "::endgroup::"

SDL_ARGS=(-DSDL2_INCLUDE_DIRS="$OUT/include/SDL2" -DSDL2_LIBRARIES="$OUT/lib/libSDL2.a")

echo "::group::FNA3D $FNA_TAG"
clone https://github.com/FNA-XNA/FNA3D.git "$FNA_TAG" "$WORK/fna3d"
clone https://github.com/lz4/lz4.git "$LZ4_TAG" "$WORK/lz4"      # packs pictures in memory
python3 "$(dirname "$0")/patch_fna3d.py" "$WORK/fna3d" "$WORK/lz4"
cmake -S "$WORK/fna3d" -B "$WORK/fna3d-build" "${IOS_CMAKE[@]}" "${SDL_ARGS[@]}" \
    -DBUILD_SDL3=OFF -DTRACING_SUPPORT=OFF
cmake --build "$WORK/fna3d-build" --parallel
find "$WORK/fna3d-build" -name '*.a' -exec cp {} "$OUT/lib/" \;
echo "::endgroup::"

echo "::group::FAudio $FNA_TAG"
clone https://github.com/FNA-XNA/FAudio.git "$FNA_TAG" "$WORK/faudio"
# Three tables with pointers in them are packed without alignment, which Apple's linker refuses.
sed -i '' -E 's/^([[:space:]]*)static F3DAUDIO_DISTANCE_CURVE (.*=)/\1static __attribute__((aligned(8))) F3DAUDIO_DISTANCE_CURVE \2/' \
    "$WORK/faudio/src/F3DAudio.c" "$WORK/faudio/src/FACT3D.c"
[ "$(cat "$WORK"/faudio/src/F*3D*.c | grep -c 'aligned(8)')" = 3 ]
cmake -S "$WORK/faudio" -B "$WORK/faudio-build" "${IOS_CMAKE[@]}" "${SDL_ARGS[@]}" \
    -DBUILD_SDL3=OFF -DBUILD_UTILS=OFF -DBUILD_TESTS=OFF
cmake --build "$WORK/faudio-build" --parallel
find "$WORK/faudio-build" -name '*.a' -exec cp {} "$OUT/lib/" \;
echo "::endgroup::"

echo "::group::Theorafile"
clone https://github.com/FNA-XNA/Theorafile.git master "$WORK/theorafile"
# Theorafile is a single static library from a handful of C files; its Makefile targets
# desktop, so compile it directly.
TF="$WORK/theorafile"
CC="$(xcrun --sdk $SDKNAME -f clang)"
CFLAGS=(-isysroot "$SDK" -arch $CPU $MINFLAG="$MIN_IOS" -O2 -I"$TF" -I"$TF/lib" -I"$TF/lib/ogg" -I"$TF/lib/vorbis" -I"$TF/lib/theora")
mkdir -p "$WORK/tf-obj"
# Source list from Theorafile's Makefile (generic C only; its ARM intrinsics need NEON flags
# that don't matter for video playback speed here).
TFSRC="theorafile.c lib/ogg/bitwise.c lib/ogg/framing.c"
for f in analysis bitrate block codebook envelope floor0 floor1 vinfo lookup lpc lsp mapping0 mdct psy \
         registry res0 sharedbook smallft synthesis window; do TFSRC="$TFSRC lib/vorbis/$f.c"; done
for f in apiwrapper bitpack decapiwrapper decinfo decode dequant fragment huffdec idct tinfo internal \
         quant state; do TFSRC="$TFSRC lib/theora/$f.c"; done
for c in $TFSRC; do
    "$CC" "${CFLAGS[@]}" -c "$TF/$c" -o "$WORK/tf-obj/$(echo "$c" | tr '/' '_').o"
done
xcrun --sdk $SDKNAME ar rcs "$OUT/lib/libtheorafile.a" "$WORK"/tf-obj/*.o
echo "::endgroup::"

echo "SDL2 $SDL_TAG, FNA3D/FAudio $FNA_TAG, Theorafile master, LZ4 $LZ4_TAG" > "$OUT/SOURCE.txt"
ls -la "$OUT/lib"
for a in "$OUT"/lib/*.a; do echo "$(basename "$a"): $(nm -gU "$a" 2>/dev/null | grep -c ' T ') exported functions"; done
