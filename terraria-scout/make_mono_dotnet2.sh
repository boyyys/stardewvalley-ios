#!/usr/bin/env bash
# Builds two .NET installs side by side, both runtime version $VERSION:
#   dotnet-clr   the normal runtime (CoreCLR)
#   dotnet-mono  the same install with Microsoft's Mono runtime pack swapped in, and then the
#                project's own patched Mono (runtime + CoreLib) on top, if given
# Usage: make_mono_dotnet2.sh <work dir> <rid, e.g. osx-x64> <version, e.g. 9.0.22> [patched mono dir]
set -euo pipefail
W="$(mkdir -p "$1" && cd "$1" && pwd)"
RID="$2"
VER="$3"
CUSTOM="${4:-}"
cd "$W"
curl -fsSL --retry 5 -o dotnet-install.sh https://dot.net/v1/dotnet-install.sh
bash dotnet-install.sh --version "$VER" --runtime dotnet --install-dir "$W/dotnet-clr" >/dev/null
ls "$W/dotnet-clr/shared/Microsoft.NETCore.App"
rm -rf "$W/dotnet-mono" && cp -a "$W/dotnet-clr" "$W/dotnet-mono"
FW="$W/dotnet-mono/shared/Microsoft.NETCore.App/$VER"
case "$RID" in osx-*) EXT=dylib ;; *) EXT=so ;; esac
if [ -z "$CUSTOM" ]; then
    # Microsoft's Mono runtime pack (published for desktop up to .NET 8)
    PKG=microsoft.netcore.app.runtime.mono.$RID
    curl -fsSL --retry 5 -o mono.nupkg "https://api.nuget.org/v3-flatcontainer/$PKG/$VER/$PKG.$VER.nupkg"
    rm -rf mono-pack && mkdir mono-pack && unzip -q mono.nupkg -d mono-pack
    TFM=$(ls mono-pack/runtimes/$RID/lib | sort -V | tail -1)
    cp -f mono-pack/runtimes/$RID/lib/$TFM/*.dll "$FW/"
    find mono-pack/runtimes/$RID/native -maxdepth 1 -type f -exec cp -f {} "$FW/" \;
else
    # The project's own Mono: only the runtime and CoreLib differ from CoreCLR's install (as in
    # scripts/test_desktop.sh); the rest of the class library is shared.
    cp -f "$CUSTOM/libcoreclr.dylib" "$FW/libcoreclr.$EXT"
    cp -f "$CUSTOM/System.Private.CoreLib.dll" "$FW/System.Private.CoreLib.dll"
    echo "patched Mono: $(cat "$CUSTOM/SOURCE.txt" 2>/dev/null)"
fi
echo "$FW" > "$W/mono-fw.txt"
ls -la "$FW/libcoreclr.$EXT" "$FW/System.Private.CoreLib.dll"
