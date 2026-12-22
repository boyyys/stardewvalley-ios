#!/usr/bin/env python3
"""Lists an extra assembly in tModLoader.deps.json so the runtime finds it at startup
(project library, file next to tModLoader.dll).
Usage: add_to_deps.py <tModLoader.deps.json> <AssemblyName>"""
import json
import sys

path, name = sys.argv[1], sys.argv[2]
d = json.load(open(path))
target = d["runtimeTarget"]["name"]
key = f"{name}/1.0.0"
d["targets"][target][key] = {"runtime": {f"{name}.dll": {}}}
d["libraries"][key] = {"type": "project", "serviceable": False, "sha512": ""}
json.dump(d, open(path, "w"), indent=2)
print(f"added {key} to {path}")
