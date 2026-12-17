#!/usr/bin/env python3
"""Puts your own copy of Stardew Valley 1.6.15 into the app that GitHub built.

Mac or Windows, Python 3.9+, nothing to install. Nothing is uploaded and your game
folder is only read, never changed.

    python3 scripts/package_ipa.py --build ~/Downloads/StardewValley-iOS-Shell.zip

It looks for the game in the usual Steam folders; add --game "<folder>" if it can't find it.
"""
import argparse
import os
import platform
import shutil
import stat
import subprocess
import sys
import tempfile
import time
import zipfile
from pathlib import Path

GAME_VERSION = "1.6.15"
GAME_DLL = "Stardew Valley.dll"
SHELL = "StardewValley-iOS-Shell-unsigned.ipa"
BASE = "SVMono-dotnet-base.zip"
APP = "Payload/StardewValley.app"
EXECUTABLES = {f"{APP}/StardewValley", f"{APP}/Frameworks/libSkiaSharp.framework/libSkiaSharp"}
FAST = {".xnb", ".png", ".wav", ".ogg", ".xwb", ".xsb"}  # barely compress; don't waste time on them
REQUIRED = [
    "StardewValley", "Info.plist", "Frameworks/libSkiaSharp.framework/libSkiaSharp",
    "dotnet/System.Private.CoreLib.dll", "dotnet/StardewModdingAPI.dll", f"dotnet/{GAME_DLL}",
    "dotnet/MonoGame.Framework.dll", "dotnet/StardewValley.GameData.dll", "dotnet/xTile.dll",
    "dotnet/System.Data.HashFunction.xxHash.dll", "dotnet/Mono.Cecil.Rocks.dll",
    "dotnet/SkiaSharp.dll", "dotnet/0Harmony.dll", "dotnet/StS2Mono.Harmony.dll",
    "dotnet/SVMono.Bootstrap.dll", "dotnet/SVMono.GameFixes.dll", "Content/Effects/ShadowRemove.mgfxo",
]


def stop(message):
    sys.exit(f"\nStopped: {message}")


def patcher_name():
    if sys.platform == "win32":
        return "SVMono.SmapiPatcher.exe"
    if sys.platform == "darwin":
        # A Python running under Rosetta reports x86_64, which still runs fine.
        return f"SVMono.SmapiPatcher-osx-{'arm64' if platform.machine() == 'arm64' else 'x64'}"
    stop("run this on a Mac or Windows PC")


def steam_folders():
    home = Path.home()
    if sys.platform == "darwin":
        yield home / "Library/Application Support/Steam/steamapps/common/Stardew Valley"
        return
    for drive in "CDEFG":
        for base in ("Program Files (x86)/Steam", "SteamLibrary", "Steam"):
            yield Path(f"{drive}:/") / base / "steamapps/common/Stardew Valley"


def locate_game(folder):
    """Returns (folder holding the game DLLs, Content folder), or None.

    Windows keeps both in one folder; the Mac version splits them inside Contents/."""
    for root in (folder, folder / "Stardew Valley.app"):
        for dlls, content in ((root, root / "Content"),
                              (root / "Contents/MacOS", root / "Contents/Resources/Content")):
            if (dlls / GAME_DLL).is_file() and content.is_dir():
                return dlls, content
    return None


def find_game(given):
    if given:
        found = locate_game(Path(given).expanduser())
        return found or stop(f"no Stardew Valley found in {given}. In Steam: right-click the game > Manage > Browse local files.")
    for folder in steam_folders():
        found = locate_game(folder)
        if found:
            return found
    stop('couldn\'t find the game. Add --game "<folder>" (Steam: right-click the game > Manage > Browse local files).')


def check_version(dlls):
    data = (dlls / GAME_DLL).read_bytes()
    if GAME_VERSION.encode("utf-16-le") not in data and GAME_VERSION.encode() not in data:
        stop(f"this doesn't look like Stardew Valley {GAME_VERSION}, the only version this project supports.")


def safe_extract(archive, dest):
    """Extracts a zip, refusing entries that would land outside dest."""
    dest = dest.resolve()
    with zipfile.ZipFile(archive) as z:
        for name in z.namelist():
            target = (dest / name).resolve()
            if target != dest and dest not in target.parents:
                stop(f"unsafe path in {archive}: {name}")
        z.extractall(dest)


def find_one(folder, name):
    hits = [p for p in folder.rglob(name) if p.is_file()]
    return hits[0] if hits else stop(f"{name} isn't in the GitHub download. Was the build green?")


def write_ipa(stage, out):
    files = sorted(p for p in (stage / "Payload").rglob("*") if p.is_file() and p.name != ".DS_Store")
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, allowZip64=True) as z:
        for path in files:
            name = path.relative_to(stage).as_posix()
            info = zipfile.ZipInfo(name, time.localtime()[:6])
            info.create_system = 3  # Unix, so iOS installers keep the executable bit
            info.external_attr = (0o100755 if name in EXECUTABLES else 0o100644) << 16
            info.compress_type = zipfile.ZIP_DEFLATED
            level = 1 if path.suffix.lower() in FAST else 6
            info.file_size = path.stat().st_size
            z.writestr(info, path.read_bytes(), compresslevel=level)
    return len(files)


def verify(out):
    with zipfile.ZipFile(out) as z:
        names = set(z.namelist())
        missing = [r for r in REQUIRED if f"{APP}/{r}" not in names]
        if missing:
            stop("the finished app is missing: " + ", ".join(missing))
        for name in EXECUTABLES:
            if (z.getinfo(name).external_attr >> 16) != 0o100755:
                stop(f"{name} lost its executable flag")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--build", required=True, help="the zip (or folder) downloaded from GitHub Actions")
    ap.add_argument("--game", help="your Stardew Valley folder")
    ap.add_argument("--out", default="StardewValley-personal.ipa", help="file to create")
    args = ap.parse_args()

    build = Path(args.build).expanduser()
    if not build.exists():
        stop(f"can't find {build}")
    dlls, content = find_game(args.game)
    check_version(dlls)
    out = Path(args.out).expanduser().resolve()
    print(f"Game:  {dlls}")

    with tempfile.TemporaryDirectory(prefix="stardew-ipa-") as tmp:
        tmp = Path(tmp)
        if build.is_file():
            print("[1/5] Unpacking the GitHub download...")
            safe_extract(build, tmp / "build")
            build = tmp / "build"
        shell, base, patcher = (find_one(build, n) for n in (SHELL, BASE, patcher_name()))

        print("[2/5] Unpacking the app...")
        stage = tmp / "stage"
        safe_extract(shell, stage)
        app = stage / APP
        if not app.is_dir():
            stop("the app shell has an unexpected layout")
        safe_extract(base, app)
        dotnet = app / "dotnet"

        print("[3/5] Preparing the game code for iPhone...")
        patcher.chmod(patcher.stat().st_mode | stat.S_IXUSR)
        result = subprocess.run([str(patcher), "patch-game", str(dlls), str(dotnet / "SVMono.GameFixes.dll"), str(dotnet)])
        if result.returncode:
            stop("the game patcher failed. Copy everything above and send it to Claude.")
        # A new stamp makes the app refresh its files when you install over an older copy.
        stamp = dotnet / "BUNDLE_STAMP.txt"
        old = stamp.read_text("utf-8").strip() if stamp.exists() else GAME_VERSION
        stamp.write_text(f"{old}-pc1615-{time.strftime('%Y%m%d%H%M%S')}", "utf-8")

        print("[4/5] Copying the game's art, maps and sound...")
        shutil.copytree(content, app / "Content", dirs_exist_ok=True)
        # The files changed, so the shell's old signature no longer applies; your sideloading app signs it again.
        shutil.rmtree(app / "_CodeSignature", ignore_errors=True)

        print("[5/5] Packing (takes a few minutes)...")
        part = out.with_name(out.name + ".part")
        count = write_ipa(stage, part)
        verify(part)
        os.replace(part, out)

    print(f"\nDone: {out}  ({out.stat().st_size / 1e6:.0f} MB, {count} files)")
    print("This contains your copy of the game. Don't share it or upload it anywhere.")


if __name__ == "__main__":
    main()
