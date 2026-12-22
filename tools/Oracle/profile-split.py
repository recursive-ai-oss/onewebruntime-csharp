#!/usr/bin/env python3
"""Splits a CPU profile of one page load by the library doing the work.

    dotnet-trace collect --providers Microsoft-DotNETCore-SampleProfiler --format speedscope -o page.nettrace -- \\
        Oracle sites engine <recording> <out>
    profile-split.py page.speedscope.json

Time is the busiest thread's (the page's). A sample counts for the innermost frame that belongs to one of the libraries, so
work a library does in the base class library (collections, strings, allocation) counts as its own.
"""
import json
import re
import sys
from collections import Counter

AREAS = [
    ("OneEcma parse/compile", r"OneEcma.*\b(Parser|Lexer|Scanner|Tokenizer|Parsing|Compil|Emitter|Binder|Scope)"),
    ("OneEcma run", r"OneEcma"),
    ("OneWebRuntime layout host", r"OneWebRuntime\.(Layout)\b|OneRenderLayoutProvider"),
    ("OneWebRuntime bindings", r"OneWebRuntime\..*(Js\.|Js\+|\.Bindings\.)"),
    ("OneWebRuntime other", r"RecursiveAI\.OneWebRuntime\.(?!Oracle)"),
    ("image decode/raster (OneImage)", r"OneImage"),
    ("fonts and shaping (OneFont)", r"OneFont"),
    ("OneHtml selectors", r"OneHtml\.Selectors"),
    ("OneHtml CSS/cascade", r"OneHtml\.(Css|Style|Cascade)"),
    ("OneHtml parsing", r"OneHtml\.Parsing"),
    ("OneHtml DOM", r"OneHtml"),
    ("OneRender paint/raster", r"OneRender\.(Painting|Image|Raster)"),
    ("OneRender layout", r"OneRender\.Layout"),
    ("OneRender style", r"OneRender\.(Style|Css|Cascade)"),
    ("OneRender tree/page", r"OneRender"),
    ("harness", r"OneWebRuntime\.Oracle|\bOracle!"),
]
COMPILED = [(name, re.compile(pattern)) for name, pattern in AREAS]
WAIT = re.compile(r"(Thread\.Sleep|Monitor\.Wait|SemaphoreSlim\.Wait|WaitHandle\.|ManualResetEventSlim\.Wait|LowLevelLifoSemaphore|WaitOne|SpinWait)")
PSEUDO = ("CPU_TIME", "UNMANAGED_CODE_TIME", "Threads", "Non-Activities", "(Non-Activities)")


def short(name):
    name = name.split("!", 1)[-1]
    name = name.split("(", 1)[0]
    return name.replace("RecursiveAI.", "")


def area(stack):
    for frame in reversed(stack):
        for name, pattern in COMPILED:
            if pattern.search(frame):
                return name
    return "runtime and BCL"


def main(path, top=25):
    data = json.load(open(path))
    frames = [f["name"] for f in data["shared"]["frames"]]
    threads = []
    for profile in data["profiles"]:
        samples, stack, last = Counter(), [], None
        for event in profile.get("events", []):
            if last is not None and event["at"] > last:
                samples[tuple(stack)] += event["at"] - last
            last = event["at"]
            if event["type"] == "O":
                stack.append(event["frame"])
            elif stack:
                stack.pop()
        busy = sum(w for s, w in samples.items() if any("OneWebRuntime" in frames[i] for i in s))
        threads.append((busy, samples))
    _, samples = max(threads, key=lambda t: t[0])
    areas, own, total, paths = Counter(), Counter(), Counter(), Counter()
    for indices, weight in samples.items():
        stack = [frames[i] for i in indices if not frames[i].startswith(PSEUDO)]
        if not stack:
            continue
        if WAIT.search(stack[-1]):
            areas["waiting"] += weight
            continue
        a = area(stack)
        areas[a] += weight
        ours = [short(f) for f in stack if "OneEcma" in f or "OneHtml" in f or "OneRender" in f or "OneWebRuntime" in f or "OneFont" in f or "OneImage" in f]
        if ours:
            own[ours[-1]] += weight
            for name in set(ours):
                total[name] += weight
            # The path without the repetition an interpreter's recursion gives.
            chain = []
            for name in ours:
                if name not in chain:
                    chain.append(name)
            paths[(a, " > ".join(chain[-7:]))] += weight
    everything = sum(areas.values())
    print(f"page thread: {everything / 1000:.1f} s sampled")
    for name, weight in areas.most_common():
        print(f"  {weight / everything:6.1%} {weight / 1000:7.2f} s  {name}")
    print("-- own time")
    for name, weight in own.most_common(top):
        print(f"  {weight / everything:6.1%} {name}")
    print("-- time including callees")
    for name, weight in total.most_common(top * 2):
        print(f"  {weight / everything:6.1%} {name}")
    print("-- heaviest paths")
    for (a, chain), weight in paths.most_common(top):
        print(f"  {weight / everything:6.1%} [{a}] {chain}")


if __name__ == "__main__":
    main(sys.argv[1], int(sys.argv[2]) if len(sys.argv) > 2 else 25)
