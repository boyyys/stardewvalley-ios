#!/usr/bin/env bash
# Builds two .NET 8 installs side by side:
#   dotnet-clr   the normal runtime (CoreCLR, compiles code to machine code as it runs)
#   dotnet-mono  the same install with the runtime swapped for Microsoft's Mono build,
#                which can run in interpreter-only mode like it has to on an iPhone
# Usage: make_mono_dotnet.sh <work dir>
set -euo pipefail
W="$(mkdir -p "$1" && cd "$1" && pwd)"
cd "$W"
curl -fsSL --retry 5 -o dotnet-install.sh https://dot.net/v1/dotnet-install.sh
bash dotnet-install.sh --channel 8.0 --runtime dotnet --install-dir "$W/dotnet-clr" >/dev/null
VER=$(ls "$W/dotnet-clr/shared/Microsoft.NETCore.App" | sort -V | tail -1)
echo ".NET runtime $VER"
rm -rf "$W/dotnet-mono" && cp -a "$W/dotnet-clr" "$W/dotnet-mono"
PKG=microsoft.netcore.app.runtime.mono.linux-x64
curl -fsSL --retry 5 -o mono.nupkg "https://api.nuget.org/v3-flatcontainer/$PKG/$VER/$PKG.$VER.nupkg"
rm -rf mono-pack && mkdir mono-pack && unzip -q mono.nupkg -d mono-pack
FW="$W/dotnet-mono/shared/Microsoft.NETCore.App/$VER"
cp -f mono-pack/runtimes/linux-x64/lib/net8.0/*.dll "$FW/"
find mono-pack/runtimes/linux-x64/native -maxdepth 1 -type f -exec cp -f {} "$FW/" \;
ls -la "$FW/libcoreclr.so" "$FW/System.Private.CoreLib.dll"
