#!/usr/bin/env python3
# Writes the three solid-colour PNGs the page loads (red 16x8, green 32x16, blue 64x32). Deterministic; run it to regenerate.
import struct, zlib

def png(w, h, rgb):
    raw = b''.join(b'\x00' + bytes(rgb) * w for _ in range(h))
    def chunk(t, d):
        c = struct.pack('>I', len(d)) + t + d
        return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')

for name, w, h, rgb in (('a.png', 16, 8, (200, 30, 30)), ('b.png', 32, 16, (30, 160, 60)), ('c.png', 64, 32, (30, 60, 200))):
    open(name, 'wb').write(png(w, h, rgb))
