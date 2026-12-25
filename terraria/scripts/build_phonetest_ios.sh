#!/usr/bin/env bash
# Builds the phone test app: precompiles its .NET code, links it with the patched Mono
# and packs an unsigned .ipa (device) or an .app (simulator). Contains no game or mod files.
# Usage: build_phonetest_ios.sh <ios|iossimulator> <arm64|x64> <mono dir from build_mono_ios.sh> <work dir> <out dir>
set -euo pipefail
OS="$1"; ARCH="$2"; MONO="$(cd "$3" && pwd)"; W="$(mkdir -p "$4" && cd "$4" && pwd)"; OUT="$(mkdir -p "$5" && cd "$5" && pwd)"
ROOT="$(cd "$(dirname "$0")/../.." && pwd)"
VER="${DOTNET_VERSION:-9.0.22}"
MIN=16.0
case "$ARCH" in arm64) CPU=arm64; TRIPLE="mtriple=arm64-ios," ;; x64) CPU=x86_64; TRIPLE="" ;; esac
case "$OS" in
    ios) SDKNAME=iphoneos; TARGET="$CPU-apple-ios$MIN" ;;
    iossimulator) SDKNAME=iphonesimulator; TARGET="$CPU-apple-ios$MIN-simulator" ;;
esac
SDK="$(xcrun --sdk $SDKNAME --show-sdk-path)"
CC=(xcrun --sdk $SDKNAME clang -target "$TARGET" -isysroot "$SDK")

bash "$ROOT/terraria/scripts/build_phonetest.sh" "$W"

PKG="microsoft.netcore.app.runtime.mono.$OS-$ARCH"
curl -fsSL --retry 5 -o "$W/pack.nupkg" "https://api.nuget.org/v3-flatcontainer/$PKG/$VER/$PKG.$VER.nupkg"
rm -rf "$W/pack"; mkdir "$W/pack"; unzip -q "$W/pack.nupkg" -d "$W/pack"
NATIVE="$W/pack/runtimes/$OS-$ARCH/native"; LIB="$W/pack/runtimes/$OS-$ARCH/lib/net9.0"

APP="$W/Payload/PhoneTest.app"
rm -rf "$W/Payload" "$W/aot"; mkdir -p "$APP/dotnet/pretend-mod" "$W/aot"
cp "$LIB"/*.dll "$NATIVE/System.Private.CoreLib.dll" "$APP/dotnet/"
cp "$W/phonetest"/*.dll "$APP/dotnet/"
cp "$W/phonetest/mods/MiniMod.dll" "$APP/dotnet/pretend-mod/"

# ---- precompile -------------------------------------------------------------------------
chmod +x "$MONO/cross/mono-aot-cross"
TRAMP="ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=65536,ngsharedvt-trampolines=65536"
TRAMP="$TRAMP,nftnptr-arg-trampolines=16384,nunbox-arbitrary-trampolines=16384"
printf 'extern void mono_aot_register_module(void **info);\n' > "$W/aot/modules.c"
CALLS=""
for dll in "$APP/dotnet/System.Private.CoreLib.dll" \
        $(sed "s|^|$APP/dotnet/|" "$ROOT/terraria/phonetest/precompile-libraries.txt" "$ROOT/terraria/phonetest/precompile-app.txt") \
        "$APP/dotnet/pretend-mod/MiniMod.dll"; do
    name="$(basename "$dll" .dll)"
    sym="mono_aot_module_$(echo "$name" | sed 's/[^A-Za-z0-9]/_/g')_info"
    LATE=(); [ "$name" = MiniMod ] && LATE=(TERRARIA_LAZY_STATICS=1)      # as for a real mod
    env MONO_PATH="$APP/dotnet" ${LATE[@]+"${LATE[@]}"} "$MONO/cross/mono-aot-cross" \
        --aot="static,asmonly,direct-icalls,full,interp,$TRIPLE$TRAMP,outfile=$W/aot/$name.s" "$dll" > "$W/aot/$name.log" 2>&1 \
        || { echo "precompiling $name failed"; tail -20 "$W/aot/$name.log"; exit 1; }
    "${CC[@]}" -c "$W/aot/$name.s" -o "$W/aot/$name.o"
    rm "$W/aot/$name.s"
    echo "precompiled $name ($(du -h "$W/aot/$name.o" | cut -f1)), left to the interpreter: $(grep -c 'Left to the interpreter' "$W/aot/$name.log" || true)"
    echo "extern void *$sym;" >> "$W/aot/modules.c"
    CALLS="$CALLS    mono_aot_register_module((void **)$sym);"$'\n'
done
printf 'void pt_register_precompiled(void) {\n%s}\n' "$CALLS" >> "$W/aot/modules.c"
"${CC[@]}" -c "$W/aot/modules.c" -o "$W/aot/modules.o"

# ---- .NET's own native functions, by name --------------------------------------------------
xcrun nm -gU "$NATIVE/libSystem.Native.a" 2>/dev/null | awk '$2 == "T" { print $3 }' | sed 's/^_//' \
    | grep '^SystemNative_' | LC_ALL=C sort -u > "$W/syms.txt"
{
    echo '#include <stddef.h>'
    echo 'typedef struct { const char *name; void *fn; } pt_sym;'
    sed 's/.*/extern void &(void);/' "$W/syms.txt"
    echo 'const pt_sym pt_bcl_syms[] = {'
    sed 's/.*/    { "&", (void *)& },/' "$W/syms.txt"
    echo '};'
    echo 'const size_t pt_bcl_syms_count = sizeof pt_bcl_syms / sizeof *pt_bcl_syms;'
} > "$W/syms.c"
echo "$(wc -l < "$W/syms.txt") system functions"

# ---- link -------------------------------------------------------------------------------------
"${CC[@]}" -O2 -c "$W/syms.c" -o "$W/syms.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -DPT_RID="\"$OS-$ARCH\"" -I"$NATIVE/include/mono-2.0" -c "$ROOT/terraria/phonetest/native/main.m" -o "$W/main.o"
"${CC[@]}" -o "$APP/PhoneTest" "$W/main.o" "$W/syms.o" "$W"/aot/*.o \
    "$MONO/lib/libmonosgen-2.0.a" "$MONO/lib/libmono-component-marshal-ilgen-static.a" \
    "$MONO/lib/libmono-component-hot_reload-stub-static.a" "$MONO/lib/libmono-component-debugger-stub-static.a" \
    "$MONO/lib/libmono-component-diagnostics_tracing-stub-static.a" "$NATIVE/libSystem.Native.a" \
    -framework Foundation -framework UIKit -framework Security -framework SystemConfiguration \
    -framework CoreFoundation -lc++ -lz -liconv
# Where do_jit_call keeps its LMF entry; see "Another bug in the unwinder" in patch_mono_terraria.py.
xcrun otool -tV -p _do_jit_call "$APP/PhoneTest" 2>/dev/null | head -400 | grep -m1 -B4 "_mono_push_lmf" || true
cp "$ROOT/terraria/phonetest/native/Info.plist" "$APP/Info.plist"
printf 'APPL????' > "$APP/PkgInfo"
codesign --force --sign - "$APP" || true
ls -la "$APP" | head; du -sh "$APP"

if [ "$OS" = ios ]; then
    (cd "$W" && rm -f "$OUT/PhoneTest-unsigned.ipa" && zip -q -r "$OUT/PhoneTest-unsigned.ipa" Payload)
else
    rm -rf "$OUT/PhoneTest.app"; cp -R "$APP" "$OUT/"
fi
ls -la "$OUT"
