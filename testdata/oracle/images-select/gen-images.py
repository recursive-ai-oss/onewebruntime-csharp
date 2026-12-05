#!/usr/bin/env python3
# Writes pairs of solid-colour PNGs: aN.png is 8x4 and bN.png 16x8, for N = 1..5. Deterministic.
import struct, zlib

def png(w, h, rgb):
    raw = b''.join(b'\x00' + bytes(rgb) * w for _ in range(h))
    def chunk(t, d):
        c = struct.pack('>I', len(d)) + t + d
        return c + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b'')

for n in range(1, 6):
    open('a%d.png' % n, 'wb').write(png(8, 4, (200, 30 + n, 30)))
    open('b%d.png' % n, 'wb').write(png(16, 8, (30, 160, 60 + n)))
