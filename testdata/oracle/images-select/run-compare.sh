#!/usr/bin/env bash
# Which srcset candidate the browser chooses at device pixel ratio 1 for a few arrangements (an experiment for the one divergence in ../images): compares the facts with Chrome for Testing.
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
"$oracle" trace compare "$work/chrome/images-select.log.json" "$work/ours/images-select.log.json" | tee "$work/facts.txt" || status=1
echo "facts: $work/chrome/images-select.log.json $work/ours/images-select.log.json"
exit $status
