#!/usr/bin/env python3
"""Proves whether a mod was really running in a test, not just enabled.

tModLoader turns a mod that fails to load off and carries on, so a finished world proves
nothing by itself. A mod counts as loaded only if tModLoader reported no load error AND the
saved world contains that mod's blocks (tModLoader's .twld file next to the world lists every
modded tile and wall type that is in it).
Usage: check_mods.py <run.out> <server log dir> <world.twld> <ModName>
Exit code 0 only if the mod is proven.
"""
import collections
import glob
import gzip
import hashlib
import os
import re
import struct
import sys


def read_twld(path):
    d = gzip.open(path, "rb").read()
    pos = 0

    def take(n):
        nonlocal pos
        pos += n
        return d[pos - n:pos]

    def num(fmt):
        return struct.unpack(">" + fmt, take(struct.calcsize(fmt)))[0]

    def text():
        return take(num("H")).decode("utf-8", "replace")

    def payload(t):
        if t in (1, 2, 3, 4, 5, 6):
            return num({1: "B", 2: "h", 3: "i", 4: "q", 5: "f", 6: "d"}[t])
        if t == 7:
            return take(num("i"))
        if t == 8:
            return text()
        if t == 9:
            et = num("B")
            return [payload(et) for _ in range(num("i"))]
        if t == 10:
            out = {}
            while True:
                et = num("B")
                if et == 0:
                    return out
                k = text()
                out[k] = payload(et)
        if t == 11:
            return [num("i") for _ in range(num("i"))]
        raise ValueError(f"tag type {t} at {pos}")

    t = num("B")
    text()
    return payload(t)


def main():
    out, logs, twld, mod = sys.argv[1:5]
    ok = True
    text = open(out, encoding="utf-8", errors="replace").read() if os.path.exists(out) else ""
    for f in glob.glob(os.path.join(logs, "server*.log")):
        text += open(f, encoding="utf-8", errors="replace").read()
    errors = re.findall(r"An error occurred while loading (\S+)", text)
    if errors:
        print(f"PROOF tModLoader failed to load: {', '.join(sorted(set(errors)))}")
        ok = ok and mod not in errors
    hooks = len(re.findall(rf"Hook .* added by {re.escape(mod)}\b", text))
    m = re.findall(r"Mod Load Completed in (\d+)ms", text)
    print(f"PROOF hooks added by {mod}: {hooks}; mod load times: {', '.join(m) or 'none'} ms")
    if not os.path.exists(twld):
        print(f"PROOF no {os.path.basename(twld)}: no world was saved")
        ok = False
    else:
        tag = read_twld(twld)
        used = tag.get("0header", {}).get("usedMods")
        print(f"PROOF mods recorded in the world: {used}")
        tiles = tag.get("tiles", {})
        for kind in ("tileMap", "wallMap"):
            c = collections.Counter(e.get("mod") for e in tiles.get(kind, []))
            names = sorted(e.get("name", "") for e in tiles.get(kind, []) if e.get("mod") == mod)
            print(f"PROOF {kind}: {dict(c)}; first of {mod}: {', '.join(names[:12])}")
            if kind == "tileMap" and not names:
                ok = False
        for k, v in sorted(tiles.items()):
            if isinstance(v, bytes):
                print(f"PROOF {k}: {len(v)} bytes, sha256 {hashlib.sha256(v).hexdigest()[:16]}")
    print(f"PROOF {mod} {'REALLY LOADED' if ok else 'NOT PROVEN'}")
    return 0 if ok else 1


sys.exit(main())
