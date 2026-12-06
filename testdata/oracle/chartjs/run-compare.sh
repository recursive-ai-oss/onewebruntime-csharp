#!/usr/bin/env bash
# Compares the Chart.js sample with Chrome for Testing: the same trace (mount, hover over a point, click a legend item, data from a timer and from a
# script, a resize, a scatter hover) on Chrome and on the sample's window, the facts after every step, and pixels at three steps. It also runs the
# small offsetX trace, which settles what a mouse event reports after dispatch.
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
dotnet build samples/ChartApp -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours" "$work/offset-chrome" "$work/offset-ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours" "$work/offset-chrome" "$work/offset-ours"
sh "$here/make-fixture.sh" "$art/obj/ChartApp.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
status=0
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/ChartApp/debug/ChartApp" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

python3 "$here/compare-facts.py" "$work/chrome/chartjs.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
for pair in "02-mounted:mounted" "06-hover-line:hover-line" "22-resized:resized"; do
  "$oracle" pixeldiff "$work/chrome/chartjs.${pair%%:*}.png" "$work/ours/${pair##*:}.png" --out "$work/diff-${pair##*:}.png" || status=1
done

# What a mouse event reports after dispatch, on both engines.
"$oracle" trace run --trace "$here/../mouse-offset/trace.json" --out "$work/offset-chrome" --fontconfig "$fontconf"
"$oracle" trace run --trace "$here/../mouse-offset/trace.json" --out "$work/offset-ours" --engine owr
"$oracle" trace compare "$work/offset-chrome/mouse-offset.log.json" "$work/offset-ours/mouse-offset.log.json" | tee "$work/offset.txt" || status=1

echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff-*.png"
exit $status
