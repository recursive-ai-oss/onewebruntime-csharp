#!/usr/bin/env bash
# Does a C#-only OneApp app pay for the web platform it does not use?
#
# Publishes tests/AotSmokeOneApp with NativeAOT (linux-x64) twice: once with no reference to OneWebRuntime, and once with the OneApp adapter
# referenced and wired into the window, but no document with script ever made. Prints both sizes and the difference, the trim and AOT
# warning counts and whether each program ran. The pay-for-what-you-use rule says the difference is about nothing.
#
#   bash tools/size-check.sh <work folder> [--map]
#
# --map also writes the linker's map files (IlcGenerateMapFile), the place to look when the difference is not nothing: it lists what the
# trimmer kept. Needs the .NET SDK and the platform's native linker toolchain on PATH.
set -euo pipefail
work=$(mkdir -p "$1" && cd "$1" && pwd)
map=""
if [ "${2:-}" = "--map" ]; then map="-p:IlcGenerateMapFile=true"; fi
repo=$(cd "$(dirname "$0")/.." && pwd)
export ONEWEBRUNTIME_ARTIFACTS=${ONEWEBRUNTIME_ARTIFACTS:-$work/artifacts}

cd "$repo"
for adapter in none wired; do
  out="$work/publish-$adapter"
  rm -rf -- "$out"
  dotnet publish tests/AotSmokeOneApp -c Release -r linux-x64 -p:Adapter="$adapter" $map -o "$out" > "$work/publish-$adapter.log" 2>&1 || { tail -30 "$work/publish-$adapter.log"; echo "publish ($adapter) failed"; exit 1; }
done

size() { stat -c %s "$1"; }
none=$(size "$work/publish-none/AotSmokeOneApp")
wired=$(size "$work/publish-wired/AotSmokeOneApp")
for adapter in none wired; do
  warnings=$(grep -c -i 'warning' "$work/publish-$adapter.log" || true)
  if "$work/publish-$adapter/AotSmokeOneApp" > "$work/run-$adapter.txt" 2>&1; then ran=ok; else ran="FAILED (see $work/run-$adapter.txt)"; fi
  echo "$adapter: $(size "$work/publish-$adapter/AotSmokeOneApp") bytes, warning lines in the publish log: $warnings, run: $ran"
done
echo "difference: $((wired - none)) bytes ($(awk -v a="$wired" -v b="$none" 'BEGIN { printf "%.2f", (a - b) * 100 / b }') %)"
