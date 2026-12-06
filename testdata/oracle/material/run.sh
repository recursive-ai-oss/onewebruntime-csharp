#!/bin/sh
# Runs the material trace on Chrome for Testing and on our window, then compares facts and pixels. From the repository root:
#   testdata/oracle/material/run.sh <work dir>
# Needs the .NET SDK on PATH and ONEWEBRUNTIME_ARTIFACTS (build output root); fetches Chrome and the fonts under $ONEWEBRUNTIME_HOME.
# Writes <work>/chrome/material.log.json, the Chrome captures, <work>/ours.txt (the tour's facts), <work>/ours/*.png, <work>/compare.txt and <work>/pixels.txt.
set -eu
work=$(mkdir -p "$1" && cd "$1" && pwd)
root=$(pwd)
home=${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}
art=${ONEWEBRUNTIME_ARTIFACTS:?set ONEWEBRUNTIME_ARTIFACTS}
chrome=$(bash tools/Oracle/fetch/fetch-chrome.sh | tail -1)
bash tools/Oracle/fetch/fetch-fonts.sh "$home/fonts" >/dev/null
bash tools/Oracle/fetch/fontconfig.sh "$home/fonts" "$work/fonts.conf" >/dev/null
dotnet build samples/MaterialApp -c Debug -v quiet -clp:NoSummary
dotnet build tools/Oracle -c Debug -v quiet -clp:NoSummary
rm -rf "$work/fixture" "$work/chrome" "$work/ours"
sh testdata/oracle/material/make-fixture.sh "$art/obj/MaterialApp.Elements/debug_net10.0/owr-npm" "$work/fixture"
# Chrome
dotnet "$art/bin/Oracle/debug/Oracle.dll" trace run --trace "$work/fixture/trace.json" --out "$work/chrome" --chrome "${chrome% *}" --driver "${chrome#* }" --fontconfig "$work/fonts.conf" --work "$work/profile" --no-sandbox
# Ours: the sample window, headless, the same steps with real input
"$art/bin/MaterialApp/debug/MaterialApp" --headless --tour --capture "$work/ours" > "$work/ours.txt" 2> "$work/ours.err" || true
python3 testdata/oracle/material/compare-facts.py "$work/chrome/material.log.json" "$work/ours.txt" | tee "$work/compare.txt" | tail -40
for step in mounted form dialog; do
  png=$(ls "$work"/chrome/*-"$step".png | head -1)
  echo "== $step"; dotnet "$art/bin/Oracle/debug/Oracle.dll" pixeldiff "$png" "$work/ours/$step.png" --out "$work/diff-$step.png" || true
done | tee "$work/pixels.txt"
