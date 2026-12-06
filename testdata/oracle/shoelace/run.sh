#!/bin/sh
# Runs the shoelace trace on Chrome for Testing and on our window, then compares facts and pixels. From the repository root:
#   testdata/oracle/shoelace/run.sh <work dir>
# Needs the .NET SDK on PATH and ONEWEBRUNTIME_ARTIFACTS (build output root); fetches Chrome and the fonts under $ONEWEBRUNTIME_HOME.
# Writes <work>/chrome/shoelace.log.json, the Chrome captures, <work>/ours.txt (the tour's facts), <work>/ours/*.png, <work>/compare.txt and <work>/pixels.txt.
set -eu
work=$(mkdir -p "$1" && cd "$1" && pwd)
root=$(pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
art=${ONEWEBRUNTIME_ARTIFACTS:?set ONEWEBRUNTIME_ARTIFACTS}
chrome=$(bash tools/Oracle/fetch/fetch-chrome.sh | tail -1)
bash tools/Oracle/fetch/fetch-fonts.sh "$home/fonts" >/dev/null
bash tools/Oracle/fetch/fontconfig.sh "$home/fonts" "$work/fonts.conf" >/dev/null
dotnet build samples/ShoelaceApp -c Debug -v quiet -clp:NoSummary
dotnet build tools/Oracle -c Debug -v quiet -clp:NoSummary
rm -rf "$work/fixture" "$work/chrome" "$work/ours"
sh testdata/oracle/shoelace/make-fixture.sh "$art/obj/ShoelaceApp.Elements/debug_net10.0/owr-npm" "$work/fixture"
# Chrome
dotnet "$art/bin/Oracle/debug/Oracle.dll" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --chrome "${chrome% *}" --driver "${chrome#* }" --fontconfig "$work/fonts.conf" --work "$work/profile" --no-sandbox
# Ours: the sample window, headless, the same steps with real input
"$art/bin/ShoelaceApp/debug/ShoelaceApp" --headless --tour --capture "$work/ours" > "$work/ours.txt" 2> "$work/ours.err" || true
python3 testdata/oracle/shoelace/compare-facts.py "$work/chrome/shoelace.log.json" "$work/ours.txt" | tee "$work/compare.txt" | tail -40
for step in mounted dialog-open tooltip-open; do
  png=$(ls "$work"/chrome/*-"$step".png | head -1)
  echo "== $step"; dotnet "$art/bin/Oracle/debug/Oracle.dll" pixeldiff "$png" "$work/ours/$step.png" --out "$work/diff-$step.png" || true
done | tee "$work/pixels.txt"
