#!/usr/bin/env bash
# Compares the Svelte sample with Chrome for Testing: the same 57-step trace on Chrome and on the sample's window (facts after every step), and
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
dotnet build samples/SvelteApp -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours"
sh "$here/make-fixture.sh" "$art/obj/SvelteApp.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/SvelteApp/debug/SvelteApp" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

status=0
python3 "$here/compare-facts.py" "$work/chrome/svelte.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
for pair in "02-mounted:mounted" "27-filled-the-form:filled-the-form" "34-panel-shown:panel-shown" "56-pointer-and-theme:final"; do
  "$oracle" pixeldiff "$work/chrome/svelte.${pair%%:*}.png" "$work/ours/${pair##*:}.png" --out "$work/diff-${pair##*:}.png" || status=1
done
echo "captures: $work/chrome/*.png $work/ours/*.png $work/diff-*.png"
exit $status
