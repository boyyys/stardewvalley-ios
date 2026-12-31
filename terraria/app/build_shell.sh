#!/usr/bin/env bash
# Builds the kit that pack.py turns into the finished app on the owner's computer:
#   shell/tModLoader.app   the app without any game code or content
#   tools/                 the compiler and the assembly editor pack.py runs
# Contains nothing of Terraria, tModLoader or mods, so it can be downloaded from GitHub.
# Usage: build_shell.sh <ios|iossimulator> <arm64|x64> <mono dir> <fnalibs dir> <work dir> <kit dir>
set -euo pipefail
OS="$1"; ARCH="$2"; MONO="$(cd "$3" && pwd)"; FNALIBS="$(cd "$4" && pwd)"
W="$(mkdir -p "$5" && cd "$5" && pwd)"; rm -rf "$6"; KIT="$(mkdir -p "$6" && cd "$6" && pwd)"
HERE="$(cd "$(dirname "$0")" && pwd)"; ROOT="$(cd "$HERE/../.." && pwd)"
VER="${DOTNET_VERSION:-9.0.22}"; MIN=16.0
case "$ARCH" in arm64) CPU=arm64; TRIPLE="mtriple=arm64-ios," ;; x64) CPU=x86_64; TRIPLE="" ;; esac
case "$OS" in
    ios) SDKNAME=iphoneos; TARGET="$CPU-apple-ios$MIN"; HOSTCPU=arm64; CROSS=mono-aot-cross-apple-silicon ;;
    iossimulator) SDKNAME=iphonesimulator; TARGET="$CPU-apple-ios$MIN-simulator"; CROSS=mono-aot-cross
        case "$(uname -m)" in arm64) HOSTCPU=arm64 ;; *) HOSTCPU=x64 ;; esac ;;
esac
SDK="$(xcrun --sdk $SDKNAME --show-sdk-path)"
CC=(xcrun --sdk $SDKNAME clang -target "$TARGET" -isysroot "$SDK")
SWIFTLIB="$(dirname "$(xcrun --sdk $SDKNAME -f swiftc)")/../lib/swift/$SDKNAME"
APP="$KIT/shell/tModLoader.app"; mkdir -p "$APP/dotnet/runtimes" "$KIT/tools" "$W/aot"

# ---- tools ---------------------------------------------------------------------------------
dotnet build "$ROOT/terraria-scout/tmlpatch/tmlpatch.csproj" -c Release -o "$W/tmlpatch" --nologo -v q
dotnet publish "$ROOT/terraria-scout/tmlpatch/tmlpatch.csproj" -c Release -r osx-$HOSTCPU --self-contained \
    -p:DebugType=none -o "$KIT/tools/tmlpatch" --nologo -v q
cp "$MONO/cross/$CROSS" "$KIT/tools/mono-aot-cross"
cp "$HERE/pack.py" "$HERE/hook-list.txt" "$KIT/"
if [ -d "${EDITS:-}" ]; then cp -R "$EDITS" "$KIT/edits"; fi      # get_edits.sh
cp "$ROOT/terraria/scripts/patch_monomod.sh" "$W/"

# ---- .NET ------------------------------------------------------------------------------------
PKG="microsoft.netcore.app.runtime.mono.$OS-$ARCH"
curl -fsSL --retry 5 -o "$W/pack.nupkg" "https://api.nuget.org/v3-flatcontainer/$PKG/$VER/$PKG.$VER.nupkg"
rm -rf "$W/pack"; mkdir "$W/pack"; unzip -q "$W/pack.nupkg" -d "$W/pack"
NATIVE="$W/pack/runtimes/$OS-$ARCH/native"; LIB="$W/pack/runtimes/$OS-$ARCH/lib/net9.0"
cp "$LIB"/*.dll "$APP/dotnet/"
# The class library accepts a mod library under another name than the one asked for, which
# tModLoader otherwise arranges with a hook (terraria/PLAN.md, "What had to be solved").
dotnet "$W/tmlpatch/tmlpatch.dll" "$NATIVE/System.Private.CoreLib.dll" "$APP/dotnet/System.Private.CoreLib.dll" \
    "forward:System.Runtime.Loader.AssemblyLoadContext::ValidateAssemblyNameWithSimpleName=System.Runtime.Loader.AssemblyLoadContext::GetRuntimeAssembly"
dotnet build "$HERE/Host/TerrariaHost.csproj" -c Release -o "$W/host" --nologo -v q
cp "$W/host/TerrariaHost.dll" "$APP/dotnet/"
echo "tModLoader looks for a folder with this name next to Steamworks.NET.dll." > "$APP/dotnet/runtimes/README.txt"

chmod +x "$MONO/cross/mono-aot-cross"
TRAMP="ntrampolines=65536,nrgctx-trampolines=65536,nimt-trampolines=65536,ngsharedvt-trampolines=65536"
TRAMP="$TRAMP,nftnptr-arg-trampolines=16384,nunbox-arbitrary-trampolines=16384"
printf 'extern void mono_aot_register_module(void **info);\n' > "$W/aot/modules.c"
CALLS=""
for name in System.Private.CoreLib $(sed 's/\.dll$//' "$ROOT/terraria/phonetest/precompile-libraries.txt"); do
    sym="mono_aot_module_$(echo "$name" | sed 's/[^A-Za-z0-9]/_/g')_info"
    # The two limits: as BUILD_IN in pack.py
    MONO_INLINELIMIT=60 MONO_INLINECOST=120 MONO_PATH="$APP/dotnet" "$MONO/cross/mono-aot-cross" \
        --aot="static,asmonly,direct-icalls,full,interp,$TRIPLE$TRAMP,outfile=$W/aot/$name.s" "$APP/dotnet/$name.dll" > "$W/aot/$name.log" 2>&1 \
        || { echo "precompiling $name failed"; tail -20 "$W/aot/$name.log"; exit 1; }
    "${CC[@]}" -c "$W/aot/$name.s" -o "$W/aot/$name.o"; rm "$W/aot/$name.s"
    echo "precompiled $name ($(du -h "$W/aot/$name.o" | cut -f1))"
    echo "extern void *$sym;" >> "$W/aot/modules.c"
    CALLS="$CALLS    mono_aot_register_module((void **)$sym);"$'\n'
done
printf 'void app_register_precompiled(void) {\n%s}\n' "$CALLS" >> "$W/aot/modules.c"
"${CC[@]}" -c "$W/aot/modules.c" -o "$W/aot/modules.o"

# ---- native functions .NET code calls, by name ---------------------------------------------------
NETLIBS=("$NATIVE/libSystem.Native.a" "$NATIVE/libSystem.IO.Compression.Native.a" \
    "$NATIVE/libSystem.Security.Cryptography.Native.Apple.a" "$NATIVE/libSystem.Net.Security.Native.a")
GAMELIBS=("$FNALIBS"/lib/*.a)
for lib in "${NETLIBS[@]}" "${GAMELIBS[@]}"; do
    xcrun nm -gU "$lib" 2>/dev/null | awk '$2 == "T" { print $3 }' | sed 's/^_//'
done | grep -E '^(SystemNative_|CompressionNative_|Brotli(Encoder|Decoder)|AppleCryptoNative_|NetSecurityNative_|SDL_|FNA3D_|FAudio|FACT|F3DAudio|FAPO|XNA_|stb_vorbis_|tf_)' \
    > "$W/syms-all.txt"
printf 'mono_interp_redirect_method\nmono_sv_get_jit_arena_stats\napp_frame\napp_typing\napp_actions\napp_controller\napp_editing\napp_inset_lines\napp_hidden\napp_hitting\napp_memory\napp_memory_left\napp_more_time\napp_rest\napp_screen_width\napp_test_edit\napp_test_stick\napp_test_walk\napp_outside\napp_test_touch\napp_test_press\napp_test_tap\n' >> "$W/syms-all.txt"
LC_ALL=C sort -u "$W/syms-all.txt" > "$W/syms.txt"
{
    echo '#include <stddef.h>'
    echo 'typedef struct { const char *name; void *fn; } app_sym;'
    sed 's/.*/extern void &(void);/' "$W/syms.txt"
    echo 'const app_sym app_syms[] = {'; sed 's/.*/    { "&", (void *)& },/' "$W/syms.txt"; echo '};'
    echo 'const size_t app_syms_count = sizeof app_syms / sizeof *app_syms;'
} > "$W/syms.c"
echo "native functions: $(sed -E 's/^(SDL|FNA3D|FAudio|FACT|[A-Za-z0-9]+Native|Brotli|[A-Za-z0-9]+).*/\1/' "$W/syms.txt" | sort | uniq -c | sort -rn | head -14 | awk '{printf "%s %s, ", $2, $1}')"

# ---- link ------------------------------------------------------------------------------------------
"${CC[@]}" -O2 -Wno-incompatible-library-redeclaration -c "$W/syms.c" -o "$W/syms.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -DAPP_RID="\"$OS-$ARCH\"" -I"$NATIVE/include/mono-2.0" -c "$HERE/native/main.m" -o "$W/main.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -Wno-deprecated-declarations -c "$HERE/native/controls.m" -o "$W/controls.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -Wno-deprecated-declarations -c "$HERE/native/editor.m" -o "$W/editor.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -Wno-deprecated-declarations -DGLES_SILENCE_DEPRECATION -c "$HERE/native/loupe.m" -o "$W/loupe.o"
"${CC[@]}" -O2 -fobjc-arc -Wall -DAPP_JIT_MB=48 -c "$HERE/native/jit.m" -o "$W/jit.o"
EXTRA=(); for f in "$NATIVE"/libbrotli*.a "$NATIVE"/libz.a; do [ -f "$f" ] && EXTRA+=("$f"); done
"${CC[@]}" -o "$APP/ModLoaderApp" "$W/main.o" "$W/controls.o" "$W/editor.o" "$W/loupe.o" "$W/jit.o" "$W/syms.o" "$W"/aot/*.o \
    "$MONO/lib/libmonosgen-2.0.a" "$MONO/lib/libmono-component-marshal-ilgen-static.a" \
    "$MONO/lib/libmono-component-hot_reload-stub-static.a" "$MONO/lib/libmono-component-debugger-stub-static.a" \
    "$MONO/lib/libmono-component-diagnostics_tracing-stub-static.a" "${NETLIBS[@]}" ${EXTRA[@]+"${EXTRA[@]}"} "${GAMELIBS[@]}" \
    -ObjC -Wl,-stack_size,0x1000000 -Wl,-rpath,@executable_path/Frameworks \
    -L"$SDK/usr/lib/swift" -L"$SWIFTLIB" -Wl,-rpath,/usr/lib/swift \
    -framework Foundation -framework UIKit -framework Security -framework SystemConfiguration -framework CryptoKit \
    -framework CoreFoundation -framework OpenGLES -framework QuartzCore -framework Metal -framework CoreGraphics \
    -framework CoreAudio -framework AudioToolbox -framework AVFoundation -framework GameController -framework CoreMotion \
    -framework CoreBluetooth -weak_framework MetricKit -weak_framework CoreHaptics -framework Network -framework GSS -lc++ -lz -liconv
cp "$HERE/native/Info.plist" "$APP/Info.plist"; printf 'APPL????' > "$APP/PkgInfo"
xcrun strip -S -x "$APP/ModLoaderApp" 2>/dev/null || true

cat > "$KIT/kit.json" <<J
{ "target": "$OS-$ARCH", "cpu": "$CPU", "triple": "$TRIPLE", "trampolines": "$TRAMP", "min_ios": "$MIN",
  "tmodloader": "${TML_TAG:-v2026.10.3.1}", "terraria": "1.4.5.8",
  "terraria_md5": { "mac": ["265a011c6b866292c444f12d20e2039a", "a2182f5036c7925ea68b3f04e0bb77a3"] },
  "commit": "${GITHUB_SHA:-local}" }
J
du -sh "$APP" "$KIT"/tools/*; ls -la "$APP"
