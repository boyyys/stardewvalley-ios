"""Where the main thread's time goes, from a speedscope file of dotnet-trace.
Usage: profile.py <file.speedscope.json> [frames drawn meanwhile]"""
import collections
import json
import sys

data = json.load(open(sys.argv[1]))
frames = [f["name"] for f in data["shared"]["frames"]]
drawn = float(sys.argv[2]) if len(sys.argv) > 2 else 0


def short(name):
    head = name.split("(")[0]
    return head.split("!")[-1] if "!" in head else head


def times(p):
    own, all_, stack, since = collections.Counter(), collections.Counter(), [], None
    for e in p["events"]:
        if stack and e["at"] > since:
            spent = e["at"] - since
            own[next((s for s in reversed(stack) if s not in ("CPU_TIME", "UNMANAGED_CODE_TIME")), "?")] += spent
            for s in set(stack):
                all_[s] += spent
        since = e["at"]
        if e["type"] == "O":
            stack.append(short(frames[e["frame"]]))
        elif stack:
            stack.pop()
    return own, all_


best = max(((times(p), p["name"]) for p in data["profiles"]), key=lambda t: t[0][1].get("Terraria.Main.DoDraw", 0))
(own, all_), name = best
total = sum(own.values())
draw = all_.get("Terraria.Main.DoDraw", 0)
print(f"thread {name}: {total:.0f} ms, DoDraw {draw:.0f}, DoUpdate {all_.get('Terraria.Main.DoUpdate', 0):.0f}")
unit = f"ms a frame ({drawn:.0f} frames)" if drawn else "ms"
for title, table, n in (("own time", own, 45), ("with everything it calls", all_, 90)):
    print(f"===== {title}, {unit}")
    for k, v in table.most_common(n):
        print(f"{v / (drawn or 1):8.2f} {100 * v / total:5.1f}%  {k}"[:150])
