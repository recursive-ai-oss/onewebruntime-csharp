#!/usr/bin/env python3
"""Rebuilds src/RecursiveAI.OneWebRuntime/Data/public-suffix-list.bin from the Public Suffix List.

Usage: refresh-psl.py [path-to-public_suffix_list.dat]

Without an argument the list is downloaded from https://publicsuffix.org/list/public_suffix_list.dat. The output is the gzip of the rules, one per
line, comments and blank lines dropped, each label converted to its ASCII (punycode) form because hosts are compared in that form. The version line
and the SHA-256 of the source are printed; copy them into THIRD-PARTY-NOTICES.md. The list is data published under the Mozilla Public License 2.0.
"""
import gzip
import hashlib
import os
import sys
import urllib.request

URL = "https://publicsuffix.org/list/public_suffix_list.dat"
root = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..")
out = os.path.join(root, "src", "RecursiveAI.OneWebRuntime", "Data", "public-suffix-list.bin")

if len(sys.argv) > 1:
    raw = open(sys.argv[1], "rb").read()
else:
    with urllib.request.urlopen(URL) as r:
        raw = r.read()
text = raw.decode("utf-8")


def ascii_label(label):
    if label.isascii():
        return label.lower()
    return "xn--" + label.lower().encode("punycode").decode("ascii")


rules = []
version = ""
for line in text.splitlines():
    if line.startswith("// VERSION:"):
        version = line.split(":", 1)[1].strip()
    line = line.strip()
    if not line or line.startswith("//"):
        continue
    line = line.split()[0]
    prefix = ""
    if line.startswith("!"):
        prefix, line = "!", line[1:]
    rules.append(prefix + ".".join(ascii_label(l) if l != "*" else l for l in line.split(".")))

data = ("\n".join(rules) + "\n").encode("ascii")
with open(out, "wb") as f:
    # mtime 0 and a fixed header keep the output byte-identical for the same list.
    f.write(gzip.compress(data, 9, mtime=0))
print("version:", version)
print("sha256 :", hashlib.sha256(raw).hexdigest())
print("rules  :", len(rules), " bytes:", os.path.getsize(out))
