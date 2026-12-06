#!/usr/bin/env bash
# Does a OneApp app pay for the web platform it does not use?
#
# Publishes tests/AotSmokeOneApp with NativeAOT (linux-x64) in four shapes and prints the sizes:
#   none    no reference to OneWebRuntime (the app a C#-only team ships)
#   wired   the OneApp adapter referenced and wired into the window, no script ever run (everything on: the default)
#   lean    the same, with the script environment turned off for the publish (<OneWebRuntimeScript>false</OneWebRuntimeScript>)
#   groups  script on, the optional spec groups left out (<OneWebRuntimeExcludeGroups>)
# The rule is that an app that does not use the web platform does not carry it: wired should be close to none once it opts out (lean), and
# groups shows what leaving groups out saves a script app.
#
#   bash tools/size-check.sh <work folder> [--map]
#
# --map also writes the linker's map and size files for each shape under <work>/maps/<shape>/: the .map.xml files list what the compiler kept,
# the .mstat file opens in a size viewer. Needs the .NET SDK and the platform's native linker toolchain on PATH.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
map=""
if [ "${2:-}" = "--map" ]; then map="-p:IlcGenerateMapFile=true -p:IlcGenerateMstatFile=true -p:IlcGenerateDgmlFile=true"; fi
repo=$(cd "$(dirname "$0")/.." && pwd)
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}
shapes="none wired lean groups"

cd "$repo"
for shape in $shapes; do
  out="$work/publish-$shape"
  rm -rf -- "$out"
  # A fresh intermediate folder per shape, so the files of one publish never stand for another.
  rm -rf -- "$ONEWEBRUNTIME_ARTIFACTS/obj/AotSmokeOneApp"
  dotnet publish tests/AotSmokeOneApp -c Release -r linux-x64 -p:Adapter="$shape" $map -o "$out" > "$work/publish-$shape.log" 2>&1 || { tail -30 "$work/publish-$shape.log"; echo "publish ($shape) failed"; exit 1; }
  if [ -n "$map" ]; then
    mkdir -p "$work/maps/$shape"
    # The compiler writes them next to its object file in the intermediate folder, not into the publish folder.
    find "$ONEWEBRUNTIME_ARTIFACTS/obj/AotSmokeOneApp" -type f \( -name '*.map.xml' -o -name '*.mstat' -o -name '*.dgml.xml' -o -name '*.map' \) -exec cp -- {} "$work/maps/$shape/" \;
    echo "$shape: $(ls "$work/maps/$shape" | wc -l) map files in $work/maps/$shape"
  fi
done

size() { stat -c %s "$1"; }
for shape in $shapes; do
  warnings=$(grep -c -i 'warning' "$work/publish-$shape.log" || true)
  if "$work/publish-$shape/AotSmokeOneApp" > "$work/run-$shape.txt" 2>&1; then ran=ok; else ran="FAILED (see $work/run-$shape.txt)"; fi
  echo "$shape: $(size "$work/publish-$shape/AotSmokeOneApp") bytes, warning lines in the publish log: $warnings, run: $ran"
done
none=$(size "$work/publish-none/AotSmokeOneApp")
for shape in wired lean groups; do
  s=$(size "$work/publish-$shape/AotSmokeOneApp")
  echo "$shape - none: $((s - none)) bytes ($(awk -v a="$s" -v b="$none" 'BEGIN { printf "%.2f", (a - b) * 100 / b }') %)"
done
