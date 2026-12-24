#!/usr/bin/env bash
# Puts the iPhone app's FNA3D (patch_fna3d.py) into a tModLoader folder on ARM Linux, to test it
# there. FNA3D and the game have to share one SDL2, so the system's replaces tModLoader's.
# Usage: build_fna3d.sh <work dir with tml/>
set -euo pipefail
W="$1"; HERE="$(cd "$(dirname "$0")" && pwd)"; NATIVES="$W/tml/Libraries/Native/Linux-arm64"
sudo apt-get install -y -qq libsdl2-dev cmake ninja-build >/dev/null
rm -rf "$W/fna3d"; git clone -q --depth 1 --recursive --shallow-submodules --branch 23.10 https://github.com/FNA-XNA/FNA3D.git "$W/fna3d"
rm -rf "$W/lz4"; git clone -q --depth 1 --branch v1.10.0 https://github.com/lz4/lz4.git "$W/lz4"
python3 "$HERE/../../terraria/scripts/patch_fna3d.py" "$W/fna3d" "$W/lz4"
cmake -S "$W/fna3d" -B "$W/fna3d/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DCMAKE_POLICY_VERSION_MINIMUM=3.5 >/dev/null
cmake --build "$W/fna3d/build" 2>&1 | grep -iE "warning|error|Linking" || true
cp "$(readlink -f "$W/fna3d/build/libFNA3D.so")" "$NATIVES/libFNA3D.so.0"
cp "$(readlink -f /usr/lib/aarch64-linux-gnu/libSDL2-2.0.so.0)" "$NATIVES/libSDL2-2.0.so"
ls -la "$NATIVES"
