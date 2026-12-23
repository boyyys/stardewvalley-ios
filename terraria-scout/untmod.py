#!/usr/bin/env python3
"""Takes one file out of a .tmod mod file (tModLoader's format, see its TmodFile.cs).
Usage: untmod.py <mod.tmod> <name inside, e.g. CalamityMod.dll> <output file>"""
import struct
import sys
import zlib

path, wanted, out = sys.argv[1:4]
f = open(path, "rb")


def text():
    n = shift = 0
    while True:  # .NET's 7-bit encoded length
        b = f.read(1)[0]
        n |= (b & 0x7F) << shift
        if b < 0x80:
            return f.read(n).decode("utf-8")
        shift += 7


def int32():
    return struct.unpack("<i", f.read(4))[0]


assert f.read(4) == b"TMOD", "not a .tmod file"
tml = text()
f.read(20 + 256)  # hash, signature
int32()  # data length
name, version = text(), text()
files = [(text(), int32(), int32()) for _ in range(int32())]
start = f.tell()
for entry, length, stored in files:
    if entry == wanted:
        f.seek(start)
        data = f.read(stored)
        if stored != length:
            data = zlib.decompress(data, -15)
        assert len(data) == length
        open(out, "wb").write(data)
        print(f"{name} {version} (built for tModLoader {tml}): {wanted}, {length} bytes")
        sys.exit(0)
    start += stored
sys.exit(f"{wanted} is not in {path}")
