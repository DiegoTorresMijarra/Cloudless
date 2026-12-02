"""Spike S6 (issue 0065): writes a decompression-bomb PNG (150 MP, 8-bit grey, one colour) without decoding anything.

Usage: python3 -I make-bomb.py samples/bomb150mp.png
The file is a few hundred KiB; a decoder that does not check the dimensions first needs 150 MB of pixels.
"""
import struct
import sys
import zlib

W, H = 15000, 10000


def chunk(tag: bytes, data: bytes) -> bytes:
    return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)


row = b"\x00" + b"\x00" * W  # filter 0 + black pixels
compressor = zlib.compressobj(9)
idat = b"".join(compressor.compress(row) for _ in range(H)) + compressor.flush()
with open(sys.argv[1], "wb") as f:
    f.write(b"\x89PNG\r\n\x1a\n")
    f.write(chunk(b"IHDR", struct.pack(">IIBBBBB", W, H, 8, 0, 0, 0, 0)))
    f.write(chunk(b"IDAT", idat))
    f.write(chunk(b"IEND", b""))
