#!/usr/bin/env bash
# Compares the image page with Chrome for Testing: the facts the page computes (events, natural sizes, currentSrc), the layout of the images and
# the pixels of the capture; with WPT=1 it also runs the-img-element web-platform-tests on both engines.
#   run-compare.sh <work folder>        needs dotnet on PATH and the fetched Chrome and fonts (tools/Oracle/fetch)
# Exit status is 1 when anything differs. Images are solid colours scaled by the engines, so edge pixels can differ by resampling.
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
"$oracle" trace run --trace "$trace" --out "$work/ours" --engine headless || exit 2
"$oracle" trace compare "$work/chrome/images.log.json" "$work/ours/images.log.json" | tee "$work/facts.txt" || status=1
png=images.02-loaded-images.png
"$oracle" pixeldiff "$work/chrome/$png" "$work/ours/$png" --out "$work/diff.png" || status=1

if [ "${WPT:-0}" = 1 ]; then
  # The the-img-element tests, on our engine against the floors and on Chrome for the same counts.
  "$repo/tools/Oracle/fetch/fetch-wpt.sh" html/semantics/embedded-content/the-img-element css/css-images css/css-sizing > /dev/null || exit 2
  rev=$(sed -n 's/.*"revision": *"\([0-9a-f]*\)".*/\1/p' "$repo/tests/wpt/floors.json" | head -1)
  dir=html/semantics/embedded-content/the-img-element
  "$oracle" wpt run --wpt "$home/wpt/$rev" --dir $dir --engine owr --out "$work/wpt-owr.json" > "$work/wpt-owr.log" || status=1
  tail -3 "$work/wpt-owr.log"
  "$oracle" wpt floors check --report "$work/wpt-owr.json" --floors "$repo/tests/wpt/floors.json" || status=1
  "$oracle" wpt run --wpt "$home/wpt/$rev" --dir $dir --fontconfig "$fontconf" --out "$work/wpt-chrome.json" > "$work/wpt-chrome.log" || status=1
  tail -3 "$work/wpt-chrome.log"
fi
echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff.png"
exit $status
