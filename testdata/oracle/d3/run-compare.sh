#!/usr/bin/env bash
# Compares the d3 sample with Chrome for Testing: the same trace (mount, timer update, data update, transition end, wheel zoom, drag pan, hover) on
# Chrome and on the sample's window, facts after every step, and pixels at three steps.
#   run-compare.sh <work folder>        run from anywhere; needs dotnet on PATH, python3, and the fetched Chrome and fonts (tools/Oracle/fetch)
# Prints the facts differences, the pixel differences and where the captures are. Exit status is 1 when anything differs.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
art=$ONEWEBRUNTIME_ARTIFACTS

cd "$repo"
dotnet build samples/D3App -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours"
sh "$here/make-fixture.sh" "$art/obj/D3App.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/D3App/debug/D3App" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

status=0
python3 "$here/compare-facts.py" "$work/chrome/d3.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
for name in mounted transition-end panned-by-drag; do
  chrome_png=$(ls "$work"/chrome/d3.*-"$name".png | head -1)
  "$oracle" pixeldiff "$chrome_png" "$work/ours/$name.png" --out "$work/diff-$name.png" || status=1
done
echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff-*.png"
exit $status
