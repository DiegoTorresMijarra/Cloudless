"""Spike S6 (issue 0065): copies a JPEG adding a minimal EXIF APP1 segment with the Orientation tag.

Usage: python3 -I set-exif-orientation.py <in.jpg> <out.jpg> <orientation 1-8>
"""
import struct
import sys

src, dst, orientation = sys.argv[1], sys.argv[2], int(sys.argv[3])
data = open(src, "rb").read()
assert data[:2] == b"\xff\xd8", "not a JPEG"

# TIFF header (little endian) + IFD0 with one entry: Orientation (0x0112), SHORT, count 1.
tiff = b"II*\x00" + struct.pack("<I", 8)
tiff += struct.pack("<H", 1) + struct.pack("<HHIHH", 0x0112, 3, 1, orientation, 0) + struct.pack("<I", 0)
payload = b"Exif\x00\x00" + tiff
segment = b"\xff\xe1" + struct.pack(">H", len(payload) + 2) + payload

# Insert right after SOI (and after a JFIF APP0 if there is one, to keep the usual order).
pos = 2
if data[2:4] == b"\xff\xe0":
    pos = 4 + struct.unpack(">H", data[4:6])[0]
open(dst, "wb").write(data[:pos] + segment + data[pos:])
