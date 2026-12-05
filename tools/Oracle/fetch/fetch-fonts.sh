#!/usr/bin/env bash
# Fetches the pinned upstream font files listed in fonts.tsv into a directory (Liberation/, Carlito/, Caladea/,
# NotoSansSymbols2/), verifying every sha256. Re-running only fetches what is missing or wrong.
# Usage: fetch-fonts.sh [dest]      default: $ONEWEBRUNTIME_HOME/fonts
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
home="${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}"
dest="${1:-$home/fonts}"
dl="$home/downloads"
mkdir -p "$dest" "$dl"
sum() { sha256sum "$1" | cut -d' ' -f1; }
while IFS=$'\t' read -r path url member sha; do
  case "$path" in ''|'#'*) continue;; esac
  out="$dest/$path"
  if [ -f "$out" ] && [ "$(sum "$out")" = "$sha" ]; then continue; fi
  mkdir -p "$(dirname "$out")"
  file="$dl/$(printf '%s' "$url" | sha256sum | cut -c1-16)"
  [ -f "$file" ] || curl -sfL --retry 3 -o "$file" "$url"
  if [ "$member" = "-" ]; then cp "$file" "$out"
  elif [ "${url%.zip}" != "$url" ]; then unzip -p "$file" "$member" > "$out"
  else tar -xzf "$file" -O "$member" > "$out"; fi
  got=$(sum "$out")
  if [ "$got" != "$sha" ]; then echo "sha256 mismatch for $path: $got (expected $sha)" >&2; rm -f "$out"; exit 1; fi
done < "$here/fonts.tsv"
echo "$dest"
