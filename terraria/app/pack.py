#!/usr/bin/env python3
"""Makes the iPhone app from your own copy of Terraria. Runs on a Mac, on your own computer only:
the finished file holds your game, so don't share it.

    python3 pack.py            Terraria with tModLoader
    python3 pack.py --mods     the same with Calamity and More Accessory Slots, once you have
                               subscribed to them in tModLoader on this Mac

Needs Apple's Command Line Tools (xcode-select --install) and Terraria installed through Steam.
What it does: checks your Terraria, downloads tModLoader from its public GitHub releases, prepares
and precompiles its code for the iPhone, adds your game's content, and writes the .ipa file to
Downloads."""
import argparse
import concurrent.futures
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import time
import urllib.request
import zipfile
import zlib
from pathlib import Path

HERE = Path(__file__).resolve().parent
STEAM = Path.home() / "Library/Application Support/Steam/steamapps/common"
STEP = [0]
START = time.time()


def say(text):
    print(text, flush=True)


def step(text):
    STEP[0] += 1
    say(f"\n[{STEP[0]}/6] {text}   ({time.time() - START:.0f} s)")


def stop(text):
    say("\nStopped: " + text)
    sys.exit(1)


# How large a small method may be to be built into the methods that call it (Mono's own: 20 and 60).
# Together with "tiles:" a world is made in three quarters of the time (terraria/PLAN.md, "Speed").
BUILD_IN = {"MONO_INLINELIMIT": "60", "MONO_INLINECOST": "120"}


def run(cmd, log=None, env=None, cwd=None):
    p = subprocess.run([str(c) for c in cmd], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                       errors="replace", env={**os.environ, **(env or {})}, cwd=cwd)
    if log:
        Path(log).write_text(p.stdout)
    if p.returncode:
        raise RuntimeError(f"{Path(str(cmd[0])).name} failed:\n" + "\n".join(p.stdout.splitlines()[-15:]))
    return p.stdout


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


# Terraria as Steam's own console downloads an older version of it (depot 105603 is the Mac version;
# this was the current one from August 23 to November 24, 2026).
OLDER = "download_depot 105600 105603 7648670563869725321"


def program_in(folder, kit):
    return next((folder / n for n in (f"Terraria_v{kit['terraria']}.exe", "Terraria.exe") if (folder / n).is_file()), None)


def find_terraria(folder, kit):
    """The folder with Terraria's program and its Content, and the program. The same check that
    tModLoader makes at every start, made here first, so a wrong version shows up now and not on
    the phone. The installed Terraria may be newer than tModLoader accepts, so an older copy
    that Steam downloaded next to it counts too."""
    steam = STEAM.parents[1]
    places = [Path(folder)] if folder else [STEAM / "Terraria", Path("/Applications/Terraria.app")]
    if not folder:
        for content in ("steamapps/content", "Steam.AppBundle/Steam/Contents/MacOS/steamapps/content"):
            places.append(steam / content / "app_105600/depot_105603")
    found = [place / sub for place in places for sub in ("", "Terraria.app/Contents/Resources", "Contents/Resources")
             if (place / sub / "Content" / "Images").is_dir() and program_in(place / sub, kit)]
    if not found:
        stop("I can't find Terraria on this Mac. Install it through Steam first (Library > Terraria > Install), or run\n"
             "  python3 pack.py --terraria /path/to/Terraria")
    for terraria in found:
        if md5(program_in(terraria, kit)) in kit["terraria_md5"]["mac"]:
            return terraria, program_in(terraria, kit)
    stop(f"tModLoader still checks for Terraria {kit['terraria']}, and yours is another version. Keep yours as it is and\n"
         "let Steam download that version next to it:\n"
         "  1. In Terminal:  open steam://open/console\n"
         f"  2. In Steam's Console tab:  {OLDER}\n"
         "  3. Wait for \"Depot download complete\" (about 600 MB), then run this again.")


def assemblies(tml):
    """name -> file of every .NET library tModLoader uses, from its own list."""
    deps = json.loads((tml / "tModLoader.deps.json").read_text())
    target = deps["targets"][deps["runtimeTarget"]["name"]]
    every = {str(p.relative_to(tml / "Libraries")).lower(): p for p in (tml / "Libraries").rglob("*.dll")}
    found = {"tModLoader": tml / "tModLoader.dll"}
    for key, entry in target.items():
        base = (deps["libraries"][key].get("path") or key).lower()
        files = list(entry.get("runtime", {}))
        files += [f for f, i in entry.get("runtimeTargets", {}).items() if i.get("assetType") == "runtime" and i.get("rid", "").startswith("osx")]
        for rel in files:
            name = Path(rel).stem
            path = every.get(f"{base}/{rel}".lower()) or next((p for r, p in every.items() if r.endswith("/" + rel.lower())), None) \
                or next((p for r, p in sorted(every.items()) if Path(r).name == Path(rel).name.lower() and "runtimes/win" not in r), None)
            if path:
                found[name] = path
    return found


# Steam Workshop numbers: Calamity, its music (Calamity needs it), More Accessory Slots
WORKSHOP = {"CalamityMod": 2824688072, "CalamityModMusic": 2824688266, "MoreAccessories": 2825583251}


def find_mods(kit):
    """name -> .tmod file, the newest build of each mod that fits this tModLoader."""
    wanted = tuple(int(n) for n in re.findall(r"\d+", kit["tmodloader"])[:2])
    found = {}
    for name, number in WORKSHOP.items():
        builds = []
        for f in (STEAM.parent / "workshop/content/1281930" / str(number)).rglob("*.tmod"):
            v = re.match(r"(\d+)\.(\d+)", f.parent.name)
            builds.append(((int(v[1]), int(v[2])) if v else (0, 0), f))
        fits = [b for b in builds if b[0] <= wanted]
        own = Path.home() / "Library/Application Support/Terraria/tModLoader/Mods" / f"{name}.tmod"
        if fits:
            found[name] = max(fits)[1]
        elif own.is_file():
            found[name] = own
        else:
            stop(f"I can't find the mod {name} on this Mac. In Steam, open tModLoader's Workshop, subscribe to\n"
                 "Calamity Mod, Calamity Mod Music and More Accessory Slots, let them download, and run this again.")
    return found


def mod_library(tmod, name):
    """The mod's own .NET library, out of its .tmod file (tModLoader's TmodFile.cs)."""
    with open(tmod, "rb") as f:
        def text():
            n = shift = 0
            while True:
                b = f.read(1)[0]
                n |= (b & 0x7F) << shift
                if b < 0x80:
                    return f.read(n).decode("utf-8")
                shift += 7

        def number():
            return struct.unpack("<i", f.read(4))[0]

        if f.read(4) != b"TMOD":
            stop(f"{tmod} isn't a tModLoader mod.")
        text(), f.read(20 + 256), number()
        version = (text(), text())[1]
        files = [(text(), number(), number()) for _ in range(number())]
        place = f.tell()
        for entry, length, stored in files:
            if entry == f"{name}.dll":
                f.seek(place)
                data = f.read(stored)
                return version, data if stored == length else zlib.decompress(data, -15)
            place += stored
    return version, None


# What gets precompiled besides tModLoader itself; anything else runs in the interpreter.
PRECOMPILE = re.compile(r"^(tModLoader|FNA|ReLogic|TerrariaHost|MonoMod\..*|Mono\.Cecil|Newtonsoft\.Json|log4net|Ionic.*|DotNetZip|NVorbis|MP3Sharp|Hjson)$")

IOS = "System.Runtime.InteropServices.RuntimeInformation"
TRIPLE = "MonoMod.Core.Platforms.PlatformTriple"
EDITS = {
    "tModLoader": [
        "Terraria.ModLoader.Engine.LoggingHooks::Init",
        "nohook:Terraria.ModLoader.Core.AssemblyManager/AssemblyRedirects::.cctor",
        "done:Terraria.ModLoader.ModContent::JITModsAsync",
        "true:Terraria.Social.Steam.SteamedWraps::TryInitViaGameServer",
        f"swap:{IOS}::IsOSPlatform=HOST|TerrariaHost::IsOSPlatform",
        "call:Terraria.Main::DoDraw=HOST|TerrariaHost::Frame",
        "call:Terraria.Main::DoDraw=HOST|Balance::Before",
        "call?:Terraria.Main::DrawSplash=HOST|TerrariaHost::StartScreen",
        "after:Terraria.Main::DoDraw=HOST|Pace::DrawEnds",
        "call:Terraria.Main::DoUpdate=HOST|FastHooks::Refresh",
        "call:Terraria.Main::DoUpdate=HOST|Pace::UpdateBegins",
        "after:Terraria.Main::DoUpdate=HOST|Pace::UpdateEnds",
        "unless:Terraria.Main::DrawCursor=HOST|GameActions::HidePointer",
        "unless:Terraria.Main::DrawThickCursor=HOST|GameActions::HidePointer",
        "after:Terraria.Player::ItemCheck_StartActualUse=HOST|GameActions::TurnAtStart",
        "call:Terraria.Player::ItemCheck=HOST|GameActions::TurnWhile",
        "call:Terraria.Main::LoadSettings=HOST|TerrariaHost::ScreenSize",
        "after:Terraria.Main::LoadSettings=HOST|TerrariaHost::InterfaceSize",
        "call:Terraria.Main::HandleIME=HOST|TerrariaHost::Typing",
        "call:Terraria.ModLoader.UI.UIInputTextField::DrawSelf=HOST|TerrariaHost::SearchBox",
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::screenWidth=HOST|Inset::Width",
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::mouseX=HOST|Inset::Mouse",
        "adjust:Terraria.GameInput.PlayerInput::SetZoom_UI>Terraria.Main::lastMouseX=HOST|Inset::Mouse",
        "swap:System.Console::set_ForegroundColor=HOST|TerrariaHost::SetColor",
        "swap:System.Console::ResetColor=HOST|TerrariaHost::ResetColor",
        "swap:System.Diagnostics.Process::get_PrivateMemorySize64=HOST|TerrariaHost::Memory",
        "swap:System.Diagnostics.Process::get_WorkingSet64=HOST|TerrariaHost::Memory",
        "swap:System.Diagnostics.Process::GetProcesses=HOST|TerrariaHost::NoProcesses",
        "swap:System.Diagnostics.Process::Start=HOST|TerrariaHost::Open",
    ],
    "FNA": ["swap:SDL2.SDL::SDL_GetBasePath=HOST|TerrariaHost::BasePath"],
    "MonoMod.Core": [
        "str:MonoMod.Core.Platforms.Runtimes.MonoRuntime::.cctor=mhandle|_mhandle",
        f"empty:{TRIPLE}::get_Current", f"first:{TRIPLE}::GetIdentifiable", f"{TRIPLE}::Compile",
    ],
    # The short way through hooks and the precompiled copies of methods that mods edit
    # (terraria-scout/interphooks/FastHooks.cs and Baked.cs).
    "MonoMod.RuntimeDetour": ["copies:MonoMod.RuntimeDetour.DetourManager/ManagedDetourState::UpdateEndOfChain=HOST|Baked::Generate"],
    "MonoMod.Utils": ["public:MonoMod.Cil.FastDelegateInvokers", "nohash:MonoMod.Utils.DynamicReferenceManager::GetCell"],
}


def precompile(name, app, work, kit, tools, library=None):
    """One .NET library -> machine code -> Frameworks/lib<name>.dylib"""
    began = time.time()
    asm, obj, lib = work / f"{name}.s", work / f"{name}.o", app / "Frameworks" / f"lib{name}.dylib"
    out = run([tools / "mono-aot-cross", f"--aot=static,asmonly,full,interp,{kit['triple']}{kit['trampolines']},outfile={asm}",
               library or app / "dotnet" / f"{name}.dll"], log=work / f"{name}.log",
              env={"MONO_PATH": str(app / "dotnet"), **BUILD_IN, **({"TERRARIA_LAZY_STATICS": "1"} if library else {})})
    simulator = kit["target"].startswith("iossimulator")
    target = f"{kit['cpu']}-apple-ios{kit['min_ios']}" + ("-simulator" if simulator else "")
    run(["clang", "-target", target, "-c", asm, "-o", obj])
    asm.unlink()
    stub = work / "libSystem.tbd"
    run(["ld", "-dylib", "-arch", kit["cpu"], "-platform_version", "ios-simulator" if simulator else "ios", kit["min_ios"], "18.0",
         "-install_name", f"@rpath/lib{name}.dylib", "-undefined", "dynamic_lookup", "-o", lib, obj, stub])
    obj.unlink()
    run(["codesign", "--force", "--sign", "-", lib])
    left = out.count("Left to the interpreter")
    return f"    {name}: {lib.stat().st_size / 1e6:.0f} MB in {time.time() - began:.0f} s" + (f", {left} methods left to the interpreter" if left else "")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--terraria", help="where Terraria is, if it isn't in the usual Steam folder")
    ap.add_argument("--out", default=str(Path.home() / "Downloads" / "tModLoader-personal.ipa"))
    ap.add_argument("--mods", action="store_true", help="add Calamity and More Accessory Slots")
    # For the test on GitHub, which has no Terraria: placeholder content and a helper library.
    ap.add_argument("--test-content", help=argparse.SUPPRESS)
    ap.add_argument("--test-tml", help=argparse.SUPPRESS)
    ap.add_argument("--test-library", help=argparse.SUPPRESS)
    ap.add_argument("--test-edit", action="append", default=[], help=argparse.SUPPRESS)
    ap.add_argument("--test-keep", help=argparse.SUPPRESS)
    a = ap.parse_args()
    if sys.platform != "darwin":
        stop("this has to run on a Mac.")
    kit = json.loads((HERE / "kit.json").read_text())
    if subprocess.run(["xcode-select", "-p"], capture_output=True).returncode:
        subprocess.run(["xcode-select", "--install"], capture_output=True)
        stop("this Mac needs Apple's Command Line Tools. A window should have opened: click Install, wait until it is\n"
             "done, and run this again.")
    free = shutil.disk_usage(HERE).free / 1e9
    if free < 8:
        stop(f"only {free:.0f} GB are free on this Mac; this needs about 8.")

    step("Looking for your Terraria")
    if a.test_content:
        terraria, program = Path(a.test_content), None
        say("    placeholder content, for the test")
    else:
        terraria, program = find_terraria(a.terraria, kit)
        say(f"    {terraria}\n    version {kit['terraria']}, matches")

    mods = find_mods(kit) if a.mods else {}
    for name, f in mods.items():
        say(f"    mod: {name} ({f.stat().st_size / 1e6:.0f} MB)")

    work = HERE / "work"
    shutil.rmtree(work, ignore_errors=True)
    work.mkdir()
    # Copied by content, so files keep no "downloaded from the internet" mark that stops them running.
    tools = work / "tools"
    shutil.copytree(HERE / "tools", tools, copy_function=shutil.copyfile)
    for exe in (tools / "mono-aot-cross", tools / "tmlpatch" / "tmlpatch"):
        exe.chmod(0o755)
    app = work / "Payload" / "tModLoader.app"
    shutil.copytree(HERE / "shell" / "tModLoader.app", app, copy_function=shutil.copyfile)
    (app / "ModLoaderApp").chmod(0o755)
    (app / "Frameworks").mkdir()
    (app / "game").mkdir()

    step(f"Getting tModLoader {kit['tmodloader']}")
    tml = Path(a.test_tml) if a.test_tml else work / "tml"
    if not a.test_tml:
        saved = HERE / f"tModLoader-{kit['tmodloader']}.zip"
        if not saved.exists():
            url = f"https://github.com/tModLoader/tModLoader/releases/download/{kit['tmodloader']}/tModLoader.zip"
            subprocess.run(["curl", "-fL", "--retry", "3", "--progress-bar", "-o", str(saved) + ".part", url], check=False)
            if not Path(str(saved) + ".part").exists():
                stop("the download didn't work. Check the internet connection and run this again.")
            os.replace(str(saved) + ".part", saved)
        with zipfile.ZipFile(saved) as z:
            z.extractall(tml)

    listed = (tml / "tModLoader.dll").read_bytes()
    if not all(h.encode("utf-16-le") in listed for h in kit["terraria_md5"]["mac"]):
        stop("this tModLoader expects another version of Terraria than this kit. Get a newer kit.")

    step("Preparing its code for the iPhone")
    dotnet = app / "dotnet"
    libs = {n: p for n, p in assemblies(tml).items() if not (dotnet / f"{n}.dll").exists()}
    if a.test_library:
        libs[Path(a.test_library).stem] = Path(a.test_library)
    for name, path in libs.items():
        shutil.copyfile(path, dotnet / f"{name}.dll")
    say(f"    {len(libs)} libraries")
    patcher = tools / "tmlpatch" / "tmlpatch"
    # Methods that mods hook have to stay out of the precompiled code (terraria/PLAN.md).
    keep = [f"interp:{f}" for f in (HERE / "hook-list.txt", Path(a.test_keep or "-")) if f.is_file()]
    copies = [f"bake:{HERE / 'hook-list.txt'}|{HERE / 'edits' / 'edits.json'}", f"slots:{HERE / 'hook-list.txt'}",
              "tiles:", "unpainted:"]
    edits_for = {"tModLoader": a.test_edit + EDITS["tModLoader"] + keep + copies, "FNA": EDITS["FNA"] + keep, "ReLogic": keep,
                 **{name: EDITS[name] for name in EDITS if name.startswith("MonoMod")}}
    for name, edits in edits_for.items():
        if not edits:
            continue
        edits = [e.replace("HOST", str(dotnet / "TerrariaHost.dll")).replace("TESTLIB", str(dotnet / "standin.dll")) for e in edits]
        new = work / "edited.dll"
        out = run([patcher, dotnet / f"{name}.dll", new, *edits], log=work / f"edit-{name}.log")
        os.replace(new, dotnet / f"{name}.dll")
        say("\n".join("    " + line[:170] for line in out.splitlines()))

    step("Precompiling it (the long part, several minutes)")
    (work / "libSystem.tbd").write_text(
        "--- !tapi-tbd\ntbd-version: 4\n"
        f"targets: [ {'arm64' if kit['cpu'] == 'arm64' else 'x86_64'}-ios{'-simulator' if 'simulator' in kit['target'] else ''} ]\n"
        "install-name: '/usr/lib/libSystem.B.dylib'\n"
        f"exports:\n  - targets: [ {'arm64' if kit['cpu'] == 'arm64' else 'x86_64'}-ios{'-simulator' if 'simulator' in kit['target'] else ''} ]\n"
        "    symbols: [ dyld_stub_binder ]\n...\n")
    names = sorted((p.stem for p in dotnet.glob("*.dll") if PRECOMPILE.match(p.stem)), key=lambda n: -(dotnet / f"{n}.dll").stat().st_size)
    memory = int(subprocess.run(["sysctl", "-n", "hw.memsize"], capture_output=True, text=True).stdout or 8e9) / 1e9
    with concurrent.futures.ThreadPoolExecutor(max_workers=3 if memory > 12 else 2) as pool:
        jobs = {pool.submit(precompile, n, app, work, kit, tools): n for n in names}
        for name, f in mods.items():
            version, data = mod_library(f, name)
            if data:
                (work / f"{name}.dll").write_bytes(data)
                jobs[pool.submit(precompile, name, app, work, kit, tools, work / f"{name}.dll")] = name
        for job in concurrent.futures.as_completed(jobs):
            try:
                say(job.result())
            except RuntimeError as e:
                if jobs[job] in ("tModLoader", "FNA", "ReLogic"):
                    stop(f"precompiling {jobs[job]} didn't work.\n{e}")
                say(f"    {jobs[job]}: left to the interpreter ({str(e).splitlines()[-1][:120]})")

    step("Adding the game's content")
    shutil.copytree(tml / "Content", app / "game" / "Content")
    shutil.copytree(terraria / "Content", app / "game" / "Terraria" / "Content")
    if mods:
        (app / "game" / "Mods").mkdir()
        for name, f in mods.items():
            shutil.copyfile(f, app / "game" / "Mods" / f"{name}.tmod")
        (app / "game" / "Mods" / "enabled.json").write_text(json.dumps(list(mods)))
    # A Mac doesn't care about capital letters in file names, an iPhone does. tModLoader corrects
    # these seven at its first start, but can't inside an app.
    images = app / "game" / "Terraria" / "Content" / "Images"
    actual = {f.name.lower(): f for f in images.iterdir()}
    for name in ("NPC_517", "Gore_240", "Projectile_179", "Projectile_189", "Projectile_618", "Tiles_650", "Item_2648"):
        f = actual.get(f"{name}.xnb".lower())
        if f and f.name != f"{name}.xnb":
            f.rename(images / "renaming.tmp")
            (images / "renaming.tmp").rename(images / f"{name}.xnb")
    if program:
        # tModLoader looks for this name and compares the file with the known versions at every start.
        shutil.copyfile(program, app / "game" / "Terraria" / f"Terraria_v{kit['terraria']}.exe")
    say(f"    {sum(f.stat().st_size for f in (app / 'game').rglob('*') if f.is_file()) / 1e6:.0f} MB")

    step("Writing the app")
    if (a.mods or a.test_library) and not kit["target"].startswith("iossimulator"):
        # With mods the game needs a lot of memory. iOS allows an app more when it asks for it and the
        # program that installs it passes that on: AltStore does, Sideloadly doesn't.
        asks, exe = work / "asks.plist", work / "ModLoaderApp"
        asks.write_text('<?xml version="1.0" encoding="UTF-8"?>\n<plist version="1.0"><dict>'
                        "<key>com.apple.developer.kernel.increased-memory-limit</key><true/></dict></plist>\n")
        shutil.copy2(app / "ModLoaderApp", exe)
        run(["codesign", "--force", "--sign", "-", "--entitlements", asks, exe])
        shutil.copy2(exe, app / "ModLoaderApp")
    out = Path(a.out)
    if out.suffix == ".app":
        shutil.rmtree(out, ignore_errors=True)
        shutil.move(str(app), out)
    else:
        with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=3) as z:
            for f in sorted(app.rglob("*")):
                if f.is_file():
                    z.write(f, f.relative_to(work))
    size = sum(f.stat().st_size for f in out.rglob("*") if f.is_file()) if out.is_dir() else out.stat().st_size
    if not a.test_content:
        shutil.rmtree(work, ignore_errors=True)
    say(f"\nDone in {(time.time() - START) / 60:.0f} minutes: {out} ({size / 1e6:.0f} MB)")
    if not a.test_content:
        say("Next: open Sideloadly, drag this file in, and press Start. It holds your game, so don't share it.")


if __name__ == "__main__":
    main()
