#!/usr/bin/env python3
"""Writes stand-ins for Terraria's fonts, drawn from a font of the test machine, in the format of
ReLogic's DynamicSpriteFont. For the client test only.
Usage: make_fonts.py <Content dir>"""
import struct
import sys
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

out = Path(sys.argv[1]) / "Fonts"
out.mkdir(parents=True, exist_ok=True)
FONTS = ["/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf", "/System/Library/Fonts/Supplemental/Arial Bold.ttf"]
XNA = ", Version=4.0.0.0, Culture=neutral, PublicKeyToken=842cf8be1de50553"


def s(text):
    data = text.encode()
    assert len(data) < 128 * 128
    n, head = len(data), b""
    while n >= 128:
        head += bytes([n % 128 + 128])
        n //= 128
    return head + bytes([n]) + data


def lst(kind):
    return f"Microsoft.Xna.Framework.Content.ListReader`1[[{kind}]]"


READERS = [
    "ReLogic.Graphics.DynamicSpriteFontReader, ReLogic",
    "Microsoft.Xna.Framework.Content.Texture2DReader",
    lst("Microsoft.Xna.Framework.Rectangle, Microsoft.Xna.Framework" + XNA),
    "Microsoft.Xna.Framework.Content.RectangleReader",
    lst("System.Char, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"),
    "Microsoft.Xna.Framework.Content.CharReader",
    lst("Microsoft.Xna.Framework.Vector3, Microsoft.Xna.Framework" + XNA),
    "Microsoft.Xna.Framework.Content.Vector3Reader",
]


def font(name, size):
    face = ImageFont.truetype(next(f for f in FONTS if Path(f).exists()), size)
    chars = [chr(c) for c in range(32, 127)] + [chr(c) for c in range(0xA1, 0x100)]
    height = sum(face.getmetrics())
    cell = size + 6
    cols = 16
    rows = (len(chars) + cols - 1) // cols
    page = Image.new("RGBA", (cols * cell * 2, rows * (height + 4)), (0, 0, 0, 0))
    draw = ImageDraw.Draw(page)
    glyphs, kerning = [], []
    for i, c in enumerate(chars):
        x, y = i % cols * cell * 2, i // cols * (height + 4)
        width = max(1, round(face.getlength(c)))
        draw.text((x, y), c, font=face, fill=(255, 255, 255, 255))
        glyphs.append((x, y, width, height))
        kerning.append((0.0, float(width), 0.0))
    # premultiplied alpha, as XNA expects
    raw = bytearray(page.tobytes())
    for i in range(0, len(raw), 4):
        raw[i] = raw[i + 1] = raw[i + 2] = raw[i + 3]
    body = b"\x01" + struct.pack("<fi", 0.0, height) + b"*" + struct.pack("<i", 1)
    body += b"\x02" + struct.pack("<5i", 0, page.width, page.height, 1, len(raw)) + raw
    body += b"\x03" + struct.pack("<i", len(chars)) + b"".join(struct.pack("<4i", *g) for g in glyphs)
    body += b"\x03" + struct.pack("<i", len(chars)) + b"".join(struct.pack("<4i", 0, 0, g[2], g[3]) for g in glyphs)
    body += b"\x05" + struct.pack("<i", len(chars)) + b"".join(c.encode("utf-8") for c in chars)
    body += b"\x07" + struct.pack("<i", len(chars)) + b"".join(struct.pack("<3f", *k) for k in kerning)
    head = bytes([len(READERS)]) + b"".join(s(r) + struct.pack("<i", 0) for r in READERS) + b"\x00"
    data = head + body
    (out / f"{name}.xnb").write_bytes(b"XNBw\x05\x00" + struct.pack("<i", len(data) + 10) + data)


for name, size in [("Item_Stack", 13), ("Mouse_Text", 16), ("Death_Text", 40), ("Combat_Text", 16), ("Combat_Crit", 20)]:
    font(name, size)
print("fonts:", ", ".join(p.stem for p in sorted(out.iterdir())))
