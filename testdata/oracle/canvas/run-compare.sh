#!/usr/bin/env bash
# Compares the canvas page with Chrome for Testing: the facts the page computes (pixel reads, metrics, transforms), the layout of the canvas and
# the pixels of the capture; with WPT=1 it also runs the canvas web-platform-tests against the floors.
#   run-compare.sh <work folder>        needs dotnet on PATH and the fetched Chrome and fonts (tools/Oracle/fetch)
# Exit status is 1 when anything differs. Text pixels and `widthOfM` depend on the fonts; Chrome runs on the pinned fontconfig set.
set -uo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
export ONEWEBRUNTIME_HOME=$home
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
art=$ONEWEBRUNTIME_ARTIFACTS

cd "$repo" || exit 2
dotnet build tools/Oracle -c Release -v q -clp:NoSummary || exit 2
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null || exit 2
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null || exit 2
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf") || exit 2

oracle=$art/bin/Oracle/release/Oracle
trace=$here/trace.json
rm -rf -- "$work/chrome" "$work/ours"
mkdir -p "$work/chrome" "$work/ours"

status=0
"$oracle" trace run --trace "$trace" --out "$work/chrome" --fontconfig "$fontconf" || exit 2
"$oracle" trace run --trace "$trace" --out "$work/ours" --engine owr || exit 2
"$oracle" trace compare "$work/chrome/canvas.log.json" "$work/ours/canvas.log.json" | tee "$work/facts.txt" || status=1
png=canvas.02-shapes-gradients-transforms-shadow-clip-xor-text.png
"$oracle" pixeldiff "$work/chrome/$png" "$work/ours/$png" --out "$work/diff.png" || status=1

if [ "${WPT:-0}" = 1 ]; then
  # The canvas tests need html/canvas with its resources, the images they draw and the CanvasTest fonts.
  "$repo/tools/Oracle/fetch/fetch-wpt.sh" html/canvas images fonts > /dev/null || exit 2
  rev=$(sed -n 's/.*"revision": *"\([0-9a-f]*\)".*/\1/p' "$repo/tests/wpt/floors.json" | head -1)
  "$oracle" wpt run --wpt "$home/wpt/$rev" --dir html/canvas/element --dir html/canvas/offscreen --engine owr --out "$work/wpt.json" > "$work/wpt.log" || status=1
  tail -3 "$work/wpt.log"
  "$oracle" wpt floors check --report "$work/wpt.json" --floors "$repo/tests/wpt/floors.json" || status=1
fi
echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff.png"
exit $status
