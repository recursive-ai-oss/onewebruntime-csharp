#!/usr/bin/env bash
# Compares the router sample with Chrome for Testing: the same 45-step trace on Chrome and on the sample's window (facts after every step), and
# pixels at four steps.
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
dotnet build samples/RouterApp -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours"
sh "$here/make-fixture.sh" "$art/obj/RouterApp.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/RouterApp/debug/RouterApp" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

status=0
python3 "$here/compare-facts.py" "$work/chrome/router.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
# The captures are named <trace>.<step index>-<label>.png on Chrome's side and <label>.png on ours.
for label in mounted saved-the-user searched back-to-the-long-page; do
  chrome_png=$(ls "$work"/chrome/router.*-"$label".png | head -1)
  "$oracle" pixeldiff "$chrome_png" "$work/ours/$label.png" --out "$work/diff-$label.png" || status=1
done
echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff-*.png"
exit $status
