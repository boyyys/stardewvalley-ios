"""Draws an original 30x30 pixel-art app icon (a parsnip on a hill) and writes the sizes iOS wants."""
import math
import sys
from pathlib import Path
from PIL import Image

N = 30
out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)

SKY = [(86, 170, 232), (110, 186, 238), (138, 202, 243), (168, 220, 247)]
CLOUD, CLOUD_SH = (255, 255, 255), (214, 236, 250)
GRASS_TOP, GRASS, GRASS_DK, GRASS_DKR = (62, 140, 52), (112, 196, 76), (88, 170, 62), (70, 146, 52)
FLOWER, FLOWER2 = (255, 214, 92), (255, 255, 255)
ROOT, ROOT_SH, ROOT_HI, ROOT_LINE, ROOT_OUT = (246, 226, 168), (222, 190, 116), (255, 246, 214), (196, 156, 84), (110, 70, 34)
LEAF, LEAF_DK, LEAF_HI, LEAF_OUT = (78, 176, 74), (46, 124, 52), (140, 212, 100), (30, 84, 40)

px = [[None] * N for _ in range(N)]

# Sky in bands, then a hill whose top curves down toward both edges.
for y in range(N):
    for x in range(N):
        px[y][x] = SKY[min(3, y // 5)]
hill_top = [19 + round(4 * ((x - 14.5) / 14.5) ** 2) for x in range(N)]
for x in range(N):
    for y in range(hill_top[x], N):
        d = y - hill_top[x]
        px[y][x] = GRASS_TOP if d == 0 else GRASS if d < 4 else GRASS_DK if d < 7 else GRASS_DKR

# Two small clouds.
for cx, cy in ((3, 4), (22, 2)):
    for dx, dy in ((1, 0), (2, 0), (0, 1), (1, 1), (2, 1), (3, 1), (4, 1)):
        px[cy + dy][cx + dx] = CLOUD
    px[cy + 2][cx + 1] = px[cy + 2][cx + 2] = px[cy + 2][cx + 3] = CLOUD_SH

# Flowers on the grass.
for x, y, c in ((3, 25, FLOWER), (6, 27, FLOWER2), (24, 26, FLOWER), (26, 23, FLOWER2), (21, 28, FLOWER2)):
    px[y][x] = c

# Parsnip root: width per row from the shoulder down to the tip, centred at 14.5.
widths = [6, 8, 8, 8, 8, 8, 6, 6, 6, 4, 4, 4, 2, 2, 2, 1]
root_top = 12
shape = {}
for i, w in enumerate(widths):
    y = root_top + i
    if w == 1:
        xs = [15]
    else:
        start = 15 - w // 2
        xs = list(range(start, start + w))
    for k, x in enumerate(xs):
        right = len(xs) - 1 - k
        if k == 0 and w > 2:
            c = ROOT_HI
        elif right <= (1 if w >= 6 else 0) and w > 1:
            c = ROOT_SH
        else:
            c = ROOT
        shape[(x, y)] = c
# A few growth rings.
for x, y in ((13, 15), (14, 15), (16, 18), (14, 21)):
    shape[(x, y)] = ROOT_LINE

# Leaves: tapered strokes from the top of the root.
leaves = [((14.5, 12.0), (14.5, 2.0), 1.5), ((13.5, 12.0), (6.0, 6.0), 1.45), ((15.5, 12.0), (23.0, 6.5), 1.45)]
leaf = {}
for (bx, by), (tx, ty), width in leaves:
    vx, vy = tx - bx, ty - by
    length2 = vx * vx + vy * vy
    for y in range(N):
        for x in range(N):
            cx, cy = x + 0.5, y + 0.5
            t = max(0.0, min(1.0, ((cx - bx) * vx + (cy - by) * vy) / length2))
            dist = math.hypot(cx - (bx + t * vx), cy - (by + t * vy))
            radius = 0.55 + width * math.sin(math.pi * min(1.0, t * 1.15)) ** 0.8
            if t > 0.02 and dist <= radius:
                side = (cx - bx) * vy - (cy - by) * vx
                if dist < 0.6:
                    c = LEAF_DK
                elif side > 0:
                    c = LEAF_HI
                else:
                    c = LEAF
                leaf[(x, y)] = c

body = dict(leaf)
body.update({k: v for k, v in shape.items() if k[1] >= root_top})
for (x, y), c in body.items():
    px[y][x] = c
# Dark outline around root and leaves.
for y in range(N):
    for x in range(N):
        if (x, y) in body:
            continue
        near = [(x + dx, y + dy) for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1))]
        hits = [p for p in near if p in body]
        if hits:
            px[y][x] = ROOT_OUT if any(p in shape and p not in leaf for p in hits) else LEAF_OUT

img = Image.new("RGB", (N, N))
img.putdata([c for row in px for c in row])
img.save(out / "icon-30.png")
for name, scale in (("AppIcon60x60@2x.png", 4), ("AppIcon60x60@3x.png", 6)):
    img.resize((N * scale, N * scale), Image.NEAREST).save(out / name)
big = img.resize((1020, 1020), Image.NEAREST)
marketing = Image.new("RGB", (1024, 1024), SKY[0])
marketing.paste(big, (2, 2))
# Fill the 2px border by stretching the outer rows and columns.
marketing.paste(big.crop((0, 0, 1020, 1)).resize((1020, 2)), (2, 0))
marketing.paste(big.crop((0, 1019, 1020, 1020)).resize((1020, 2)), (2, 1022))
marketing.paste(marketing.crop((2, 0, 3, 1024)).resize((2, 1024)), (0, 0))
marketing.paste(marketing.crop((1021, 0, 1022, 1024)).resize((2, 1024)), (1022, 0))
marketing.save(out / "AppIcon-1024.png")
print("wrote", sorted(p.name for p in out.iterdir()))
