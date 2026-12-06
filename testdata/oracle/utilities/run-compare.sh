#!/usr/bin/env bash
# Compares the booking-form sample with Chrome for Testing: the same trace (typing a name, setting dates, guests and language, submitting) on Chrome
# and on the sample's window, and the facts after every labelled step (the formatted strings and the validation results), then pixels at two steps.
#   bash run-compare.sh <work folder>   (bash, not sh: it uses pipefail) run from anywhere; needs dotnet on PATH, python3, and the fetched Chrome and fonts (tools/Oracle/fetch)
# Prints the facts differences, the pixel differences and where the captures are. Exit status is 1 when anything differs.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
export ONEWEBRUNTIME_HOME=$home
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
# Both sides read local time in UTC: the sample's clock is the system clock with its default zone, and Chrome follows TZ.
export TZ=UTC
art=$ONEWEBRUNTIME_ARTIFACTS

cd "$repo"
dotnet build samples/UtilitiesApp -p:PublishAot=false -v q -clp:NoSummary
dotnet build tools/Oracle -v q -clp:NoSummary
"$repo/tools/Oracle/fetch/fetch-chrome.sh" > /dev/null
"$repo/tools/Oracle/fetch/fetch-fonts.sh" > /dev/null
fontconf=$("$repo/tools/Oracle/fetch/fontconfig.sh" "$home/fonts" "$work/fonts.conf")

rm -rf -- "$work/fixture" "$work/chrome" "$work/ours"
mkdir -p "$work/fixture" "$work/chrome" "$work/ours"
sh "$here/make-fixture.sh" "$art/obj/UtilitiesApp.Elements/debug_net10.0/owr-npm" "$work/fixture"

oracle=$art/bin/Oracle/debug/Oracle
status=0
"$oracle" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --fontconfig "$fontconf"
"$art/bin/UtilitiesApp/debug/UtilitiesApp" --headless --capture "$work/ours" > "$work/ours/tour.txt" 2> "$work/ours/page.log"

python3 "$here/compare-facts.py" "$work/chrome/utilities.log.json" "$work/ours/tour.txt" | tee "$work/facts.txt" | grep -v '^==' || true
grep -q 'divergences: 0' "$work/facts.txt" || status=1
for pair in "10-dates:dates" "30-submitted-invalid:submitted-invalid"; do
  "$oracle" pixeldiff "$work/chrome/utilities.${pair%%:*}.png" "$work/ours/${pair##*:}.png" --out "$work/diff-${pair##*:}.png" || status=1
done
echo "captures: $work/chrome/*.png $work/ours/*.png"
exit $status
