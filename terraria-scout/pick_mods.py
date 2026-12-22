#!/usr/bin/env python3
"""Copies the right build of each downloaded Workshop mod into the Mods folder.

Workshop items for tModLoader keep one folder per tModLoader version they were built for
(e.g. 2025.6/CalamityMod.tmod). Pick the newest one that isn't newer than the tModLoader
release being tested, and enable it.
Usage: pick_mods.py <steamcmd install dir> <tML tag, e.g. v2026.11.3.0> <Mods dir>
"""
import json
import os
import re
import shutil
import sys

ws, tag, mods_dir = sys.argv[1], sys.argv[2], sys.argv[3]
m = re.match(r"v?(\d+)\.(\d+)", tag)
tml = (int(m.group(1)), int(m.group(2)))
content = os.path.join(ws, "steamapps", "workshop", "content", "1281930")
enabled = []
for item in sorted(os.listdir(content)):
    candidates = []
    for root, _dirs, files in os.walk(os.path.join(content, item)):
        for f in files:
            if not f.endswith(".tmod"):
                continue
            folder = os.path.basename(root)
            vm = re.match(r"(\d+)\.(\d+)", folder)
            ver = (int(vm.group(1)), int(vm.group(2))) if vm else (0, 0)
            candidates.append((ver, os.path.join(root, f)))
    usable = [c for c in candidates if c[0] <= tml] or candidates
    ver, path = max(usable)
    name = os.path.splitext(os.path.basename(path))[0]
    shutil.copy2(path, os.path.join(mods_dir, name + ".tmod"))
    enabled.append(name)
    print(f"workshop {item}: using {path} (built for {ver[0]}.{ver[1]}) as {name}")
with open(os.path.join(mods_dir, "enabled.json"), "w") as f:
    json.dump(enabled, f)
