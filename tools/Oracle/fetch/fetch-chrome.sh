#!/usr/bin/env bash
# Installs the pinned Chrome for Testing build and its matching chromedriver (linux-x64) under
# $ONEWEBRUNTIME_HOME/pins/chrome-for-testing-<version>/ and verifies both archives against the sha256 pinned here.
# Both URLs are the ones the official Chrome for Testing JSON endpoint
# (https://googlechromelabs.github.io/chrome-for-testing/known-good-versions-with-downloads.json) lists for the version.
# Chrome is a black box: it is driven through chromedriver, never redistributed, never committed.
# Usage: fetch-chrome.sh     prints "<chrome path> <chromedriver path>" on the last line.
set -euo pipefail
VERSION=156.0.8078.47
BASE=https://storage.googleapis.com/chrome-for-testing-public/$VERSION/linux64
CHROME_SHA256=e6c94490f0b6b337225aeb2d2a5034858516b7017356980ba94f5176d8774a50
DRIVER_SHA256=2a5024610c53f340a1aaa5d9a3e2a4fa448be7d71cca5238bd8c3c7f16181df4
home="${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}"
dest="$home/pins/chrome-for-testing-$VERSION"
mkdir -p "$dest"
fetch() { # name sha256
  local name="$1" want="$2" zip="$dest/$1.zip"
  if [ ! -f "$dest/.$name.ok" ]; then
    curl -sfL --retry 3 -o "$zip" "$BASE/$name.zip"
    local got; got=$(sha256sum "$zip" | cut -d' ' -f1)
    if [ "$got" != "$want" ]; then echo "sha256 mismatch for $name.zip: $got (expected $want)" >&2; rm -f "$zip"; exit 1; fi
    unzip -q -o "$zip" -d "$dest"
    echo "$want  $name.zip" > "$dest/.$name.ok"
    echo "verified $name.zip sha256 $got" >&2
  fi
}
fetch chrome-linux64 "$CHROME_SHA256"
fetch chromedriver-linux64 "$DRIVER_SHA256"
chmod +x "$dest/chromedriver-linux64/chromedriver"
"$dest/chrome-linux64/chrome" --version >&2 || true
"$dest/chromedriver-linux64/chromedriver" --version >&2 || true
echo "$dest/chrome-linux64/chrome $dest/chromedriver-linux64/chromedriver"
