#!/usr/bin/env bash
# Compares the CodeMirror sample with Chrome for Testing: the same editing session (focus by a click, a typed line, a selection by Shift and the arrows,
# undo and redo, the search panel and a find, completion and picking, a long wheel scroll, a click to place the caret) on Chrome and on the sample's window,
# the facts after every step (compare-facts.py) and pixels at three steps.
#   bash run-compare.sh <work folder>   (bash, not sh: it uses pipefail) run from anywhere; needs dotnet on PATH, python3, and the fetched Chrome and fonts (tools/Oracle/fetch)
# Prints the facts differences, the pixel differences and where the captures are. Exit status is 1 when anything differs.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
export ONEWEBRUNTIME_HOME=$home
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
art=$ONEWEBRUNTIME_ARTIFACTS

cd "$repo"
dotnet build samples/EditorApp -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours"
sh "$here/make-fixture.sh" "$art/obj/EditorApp.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
status=0
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/EditorApp/debug/EditorApp" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

python3 "$here/compare-facts.py" "$work/chrome/codemirror.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
for step in mounted typed search-found; do
  chrome_png=$(ls "$work"/chrome/codemirror.*-"$step".png)
  "$oracle" pixeldiff "$chrome_png" "$work/ours/$step.png" --out "$work/diff-$step.png" || status=1
done

echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff-*.png"
exit $status
