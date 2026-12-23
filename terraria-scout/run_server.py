#!/usr/bin/env python3
"""Runs a tModLoader dedicated server until it has generated (or loaded) its world and
started listening, timing each phase, then stops it.

Usage: run_server.py <label> <timeout seconds> <command...>
Environment: RUN_UNTIL=<regular expression> stops at the first matching line instead (e.g. once
the mods are loaded).
Writes <label>.out (stdout+stderr with elapsed-second stamps) and prints a summary.
"""
import os
import re
import subprocess
import sys
import threading
import time

label, timeout = sys.argv[1], float(sys.argv[2])
cmd = sys.argv[3:]

DONE = re.compile(r"(Server started|Listening on port|Type 'help' for a list of commands)", re.I)
UNTIL = re.compile(os.environ["RUN_UNTIL"]) if os.environ.get("RUN_UNTIL") else None
MARKS = [
    ("mods_loading", re.compile(r"(Loading Mods|Finding Mods|Instantiating Mods)", re.I)),
    ("mods_loaded", re.compile(r"(Adding Recipes|Setting up\.\.\.|Mod Loading Complete|Finished loading)", re.I)),
    ("worldgen_start", re.compile(r"(Generating world|Creating world|Resetting game objects|Terrain)", re.I)),
    ("worldgen_saving", re.compile(r"(Saving world|Saving modded data)", re.I)),
]

PROGRESS = re.compile(r"^(\d+(?:\.\d+)?)% - (.*?)( - [\d.]+%)?$")
start = time.time()
marks = {}
progress = []  # (overall percent step, seconds, pass name) the first time each 5% step is reached
out = open(f"{label}.out", "w", buffering=1)
proc = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                        bufsize=0)
finished = threading.Event()
last_line = [""]


def reader():
    buf = b""
    while True:
        chunk = proc.stdout.read(4096)
        if not chunk:
            break
        buf += chunk
        # The server rewrites progress lines with \r; treat \r as a line break too.
        parts = re.split(rb"[\r\n]", buf)
        buf = parts.pop()
        for raw in parts:
            line = raw.decode("utf-8", "replace").strip()
            if not line:
                continue
            t = time.time() - start
            last_line[0] = line
            out.write(f"[{t:8.1f}] {line}\n")
            pm = PROGRESS.match(line)
            if pm:
                pct = float(pm.group(1))
                step = int(pct // 5) * 5
                if not progress or step > progress[-1][0]:
                    progress.append((step, t, pm.group(2)))
            for name, rx in MARKS:
                if name not in marks and rx.search(line):
                    marks[name] = t
            if UNTIL and UNTIL.search(line):
                finished.set()
            if DONE.search(line):
                marks.setdefault("server_started", t)
                if not UNTIL:
                    finished.set()
    finished.set()


th = threading.Thread(target=reader, daemon=True)
th.start()
ok = finished.wait(timeout)
elapsed = time.time() - start
status = "started" if "server_started" in marks else ("exited" if proc.poll() is not None else "timeout")
try:
    proc.stdin.write(b"exit\n")
    proc.stdin.flush()
except Exception:
    pass
try:
    proc.wait(20)
except subprocess.TimeoutExpired:
    proc.kill()
    proc.wait()

print(f"== {label}: {status} after {elapsed:.1f}s (exit code {proc.returncode})")
for name, t in sorted(marks.items(), key=lambda kv: kv[1]):
    print(f"   {name:16s} {t:8.1f}s")
print(f"   last line: {last_line[0][:200]}")
print("   world generation progress (overall %, seconds since launch, pass):")
for step, t, name in progress:
    print(f"   PROGRESS {step:3d}% {t:8.1f}s  {name[:60]}")
with open(f"{label}.summary", "w") as f:
    f.write(f"{label} status={status} elapsed={elapsed:.1f}\n")
    for name, t in sorted(marks.items(), key=lambda kv: kv[1]):
        f.write(f"{name}={t:.1f}\n")
    for step, t, name in progress:
        f.write(f"progress {step} {t:.1f} {name}\n")
sys.exit(0)
