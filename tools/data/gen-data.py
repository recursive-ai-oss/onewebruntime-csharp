#!/usr/bin/env python3
"""Builds src/RecursiveAI.OneWebRuntime/Data/unicode-idna.bin and encoding-indexes.bin from the files the tool fetches.

Usage: gen-data.py <source-dir> <output-dir>
Source files: IdnaMappingTable.txt, UnicodeData.txt, DerivedNormalizationProps.txt, DerivedJoiningType.txt, DerivedBidiClass.txt,
DerivedCombiningClass.txt, indexes.json. Output is deterministic.
"""
import json
import os
import re
import sys

src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)


def varint(n):
    b = bytearray()
    while True:
        x = n & 0x7F
        n >>= 7
        if n:
            b.append(x | 0x80)
        else:
            b.append(x)
            return bytes(b)


def read_ranges(name):
    """Yields (start, end, rest-fields) from a Unicode data file's data lines."""
    for line in open(os.path.join(src, name), encoding="utf-8"):
        line = line.split("#", 1)[0].strip()
        if not line:
            continue
        fields = [f.strip() for f in line.split(";")]
        rng = fields[0]
        if ".." in rng:
            a, b = rng.split("..")
        else:
            a = b = rng
        yield int(a, 16), int(b, 16), fields[1:]


buf = bytearray()


def section(entries):
    """entries: list of (start, end, value:int) sorted, non overlapping. Written as count, then delta-start, length-1, value."""
    buf.extend(varint(len(entries)))
    prev = 0
    for s, e, v in entries:
        buf.extend(varint(s - prev))
        buf.extend(varint(e - s))
        buf.extend(varint(v))
        prev = e + 1


# 1. IDNA mapping: status 0 valid (incl. deviation and STD3 valid), 1 mapped, 2 ignored, 3 disallowed.
status_codes = {"valid": 0, "deviation": 0, "disallowed_STD3_valid": 0, "mapped": 1, "disallowed_STD3_mapped": 1, "ignored": 2, "disallowed": 3}
pool = bytearray()
pool_index = {}
idna = []
for s, e, f in read_ranges("IdnaMappingTable.txt"):
    st = status_codes[f[0]]
    value = st
    if st == 1:
        cps = [int(x, 16) for x in f[1].split()]
        key = tuple(cps)
        if key not in pool_index:
            pool_index[key] = len(pool)
            pool.extend(varint(len(cps)))
            for c in cps:
                pool.extend(varint(c))
        value = st | (pool_index[key] << 2)
    idna.append((s, e, value))
idna.sort()
section(idna)
buf.extend(varint(len(pool)))
buf.extend(pool)

# 2. Canonical decompositions, general category M ranges.
decomp = []
marks = []
first = None
for line in open(os.path.join(src, "UnicodeData.txt"), encoding="utf-8"):
    f = line.rstrip("\n").split(";")
    cp = int(f[0], 16)
    gc = f[2]
    if gc[0] == "M":
        marks.append(cp)
    d = f[5]
    if d and not d.startswith("<"):
        decomp.append((cp, [int(x, 16) for x in d.split()]))
buf.extend(varint(len(decomp)))
prev = 0
for cp, ds in decomp:
    buf.extend(varint(cp - prev))
    prev = cp
    buf.extend(varint(len(ds)))
    for d in ds:
        buf.extend(varint(d))


def runs(cps):
    cps = sorted(cps)
    res = []
    for c in cps:
        if res and res[-1][1] + 1 == c:
            res[-1][1] = c
        else:
            res.append([c, c])
    return [(a, b, 0) for a, b in res]


section(runs(marks))

# 3. Combining classes, composition exclusions.
section(sorted((s, e, int(f[0])) for s, e, f in read_ranges("DerivedCombiningClass.txt") if int(f[0]) != 0))
excl = []
for line in open(os.path.join(src, "DerivedNormalizationProps.txt"), encoding="utf-8"):
    m = re.match(r"^([0-9A-F]+)(?:\.\.([0-9A-F]+))?\s*;\s*Full_Composition_Exclusion\b", line)
    if m:
        a = int(m.group(1), 16)
        b = int(m.group(2) or m.group(1), 16)
        excl.extend(range(a, b + 1))
section(runs(excl))

# 4. Joining type: C=1 D=2 L=3 R=4 T=5.
jt = {"C": 1, "D": 2, "L": 3, "R": 4, "T": 5}
section(sorted((s, e, jt[f[0]]) for s, e, f in read_ranges("DerivedJoiningType.txt") if f[0] in jt))

# 5. Bidi classes. Defaults from @missing lines first, explicit lines override.
bidi_names = ["L", "R", "AL", "EN", "ES", "ET", "AN", "CS", "NSM", "BN", "B", "S", "WS", "ON", "LRE", "LRO", "RLE", "RLO", "PDF", "LRI", "RLI", "FSI", "PDI"]
bidi = {}
missing = []
for line in open(os.path.join(src, "DerivedBidiClass.txt"), encoding="utf-8"):
    m = re.match(r"^# @missing: ([0-9A-F]+)\.\.([0-9A-F]+); (\w+)", line)
    if m:
        missing.append((int(m.group(1), 16), int(m.group(2), 16), m.group(3)))
full = {"Left_To_Right": "L", "Right_To_Left": "R", "Arabic_Letter": "AL", "European_Number": "EN", "European_Separator": "ES",
        "European_Terminator": "ET", "Arabic_Number": "AN", "Common_Separator": "CS", "Nonspacing_Mark": "NSM", "Boundary_Neutral": "BN",
        "Paragraph_Separator": "B", "Segment_Separator": "S", "White_Space": "WS", "Other_Neutral": "ON"}
ranges = []  # (start, end, cls) applied in order, later wins
for a, b, n in missing:
    ranges.append((a, b, full.get(n, n)))
for s, e, f in read_ranges("DerivedBidiClass.txt"):
    ranges.append((s, e, f[0]))
# Flatten by painting boundaries.
points = sorted({0, 0x110000} | {r[0] for r in ranges} | {r[1] + 1 for r in ranges})
flat = []
for i in range(len(points) - 1):
    a, b = points[i], points[i + 1] - 1
    cls = "L"
    for s, e, c in ranges:
        if s <= a and b <= e:
            cls = c
    if flat and flat[-1][2] == bidi_names.index(cls) and flat[-1][1] + 1 == a:
        flat[-1] = (flat[-1][0], b, flat[-1][2])
    else:
        flat.append((a, b, bidi_names.index(cls)))
section([x for x in flat if x[2] != 0])
open(os.path.join(out, "unicode-idna.bin"), "wb").write(buf)

# Encoding indexes: each index as a count and its code points (0 -> 0xFFFFFFFF "unmapped" is written as 0 and a flag via +1 shift).
idx = json.load(open(os.path.join(src, "indexes.json"), encoding="utf-8"))
names = sorted(idx.keys())
eb = bytearray()
eb.extend(varint(len(names)))
for n in names:
    nb = n.encode("ascii")
    eb.extend(varint(len(nb)))
    eb.extend(nb)
    vals = idx[n]
    eb.extend(varint(len(vals)))
    if n == "gb18030-ranges":
        for p, c in vals:
            eb.extend(varint(p))
            eb.extend(varint(c))
        continue
    prev = 0
    for v in vals:
        # null entries are stored as 0; code points as value + 1, zig-zag delta against the previous entry
        x = 0 if v is None else v + 1
        d = x - prev
        eb.extend(varint((d << 1) ^ (d >> 63) if d >= 0 else ((-d) << 1) - 1))
        prev = x
open(os.path.join(out, "encoding-indexes.bin"), "wb").write(eb)
print("idna", len(buf), "encoding", len(eb))
