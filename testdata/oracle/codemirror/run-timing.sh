#!/usr/bin/env bash
# Indicative timing, not a gate: the time the page took to make a 2,000-line editor and the time 100 typed characters took, on Chrome for Testing and on the sample's
# window, both read from the page's own clock (`performance.now()`), so the driver's cost is not in the numbers.
#   bash run-timing.sh <work folder>   run on an otherwise quiet machine; needs dotnet on PATH, python3, and the fetched Chrome and fonts (tools/Oracle/fetch)
# The sample runs as built here (Debug unless ONEWEBRUNTIME_CONFIG=Release); use a Release build and a quiet machine for numbers worth quoting.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
export ONEWEBRUNTIME_HOME=$home
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
art=$ONEWEBRUNTIME_ARTIFACTS
config=${ONEWEBRUNTIME_CONFIG:-Debug}
lower=$(printf '%s' "$config" | tr 'A-Z' 'a-z')

cd "$repo"
dotnet build samples/EditorApp -c "$config" -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome"
mkdir -p "$work/fixture" "$work/chrome"
sh "$here/make-fixture.sh" "$art/obj/EditorApp.Elements/${lower}_net10.0/owr-npm" "$work/fixture" timing.json
"$art/bin/Oracle/debug/Oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/EditorApp/$lower/EditorApp" --headless --timing > "$work/ours.txt"

python3 - "$work/chrome/codemirror-timing.log.json" "$work/ours.txt" <<'PY'
import json, sys
chrome = {e["label"]: e["value"] for e in json.load(open(sys.argv[1]))["entries"] if e.get("op") == "eval"}
ours = {}
for line in open(sys.argv[2]):
    k, v = line.split(": ", 1)
    ours[k] = json.loads(v)
def row(name, ready, start, last):
    print(f"{name:8} ready at {ready:8.1f} ms   100 typed characters {last - start:8.1f} ms")
row("chrome", chrome["ready"]["readyAt"], chrome["start"]["now"], chrome["end"]["lastActivity"])
row("ours", ours["ready"]["readyAt"], ours["typed"]["start"], ours["typed"]["lastActivity"])
PY
