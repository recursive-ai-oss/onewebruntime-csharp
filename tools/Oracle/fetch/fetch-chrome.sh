#!/usr/bin/env bash
# Installs the pinned Chrome for Testing build and its matching chromedriver (linux-x64, mac-arm64 or mac-x64) under
# $ONEWEBRUNTIME_HOME/pins/chrome-for-testing-<version>/ and verifies both archives against the sha256 pinned here.
# Both URLs are the ones the official Chrome for Testing JSON endpoint
# (https://googlechromelabs.github.io/chrome-for-testing/known-good-versions-with-downloads.json) lists for the version.
# Chrome is a black box: it is driven through chromedriver, never redistributed, never committed.
# Usage: fetch-chrome.sh     prints "<chrome path> <chromedriver path>" on the last line.
set -euo pipefail
VERSION=156.0.8078.47
case "$(uname -s)-$(uname -m)" in
  Linux-x86_64)
    PLAT=linux64; CHROME=chrome-linux64; DRIVER=chromedriver-linux64
    CHROME_SHA256=e6c94490f0b6b337225aeb2d2a5034858516b7017356980ba94f5176d8774a50
    DRIVER_SHA256=2a5024610c53f340a1aaa5d9a3e2a4fa448be7d71cca5238bd8c3c7f16181df4
    CHROME_BIN=$CHROME/chrome ;;
  Darwin-arm64)
    PLAT=mac-arm64; CHROME=chrome-mac-arm64; DRIVER=chromedriver-mac-arm64
    CHROME_SHA256=ad7f2b49a4dc679af286b1b1b386670d93ca7868079f69012d21ba0ac8293df3
    DRIVER_SHA256=f42d25b984e2185ee48a628f0e76d49fcdf2fa83f20f7c286880dddeb4a28cc9
    CHROME_BIN="$CHROME/Google Chrome for Testing.app/Contents/MacOS/Google Chrome for Testing" ;;
  Darwin-x86_64)
    PLAT=mac-x64; CHROME=chrome-mac-x64; DRIVER=chromedriver-mac-x64
    CHROME_SHA256=5a38b8e3d621514fff0775dcae678a152ce378890188c88eef79fc97aa59fccd
    DRIVER_SHA256=a2cc341313d8b14861b30a0aa1133bf8c975df7dc850b2cb50a052a1fcb4f1e9
    CHROME_BIN="$CHROME/Google Chrome for Testing.app/Contents/MacOS/Google Chrome for Testing" ;;
  *) echo "no pinned Chrome for Testing build for $(uname -s)-$(uname -m)" >&2; exit 1 ;;
esac
BASE=https://storage.googleapis.com/chrome-for-testing-public/$VERSION/$PLAT
sha() { if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }
home="${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}"
dest="$home/pins/chrome-for-testing-$VERSION"
mkdir -p "$dest"
fetch() { # name sha256
  local name="$1" want="$2" zip="$dest/$1.zip"
  if [ ! -f "$dest/.$name.ok" ]; then
    curl -sfL --retry 3 -o "$zip" "$BASE/$name.zip"
    local got; got=$(sha "$zip")
    if [ "$got" != "$want" ]; then echo "sha256 mismatch for $name.zip: $got (expected $want)" >&2; rm -f "$zip"; exit 1; fi
    unzip -q -o "$zip" -d "$dest"
    echo "$want  $name.zip" > "$dest/.$name.ok"
    echo "verified $name.zip sha256 $got" >&2
  fi
}
fetch "$CHROME" "$CHROME_SHA256"
fetch "$DRIVER" "$DRIVER_SHA256"
chmod +x "$dest/$DRIVER/chromedriver"
"$dest/$CHROME_BIN" --version >&2 || true
"$dest/$DRIVER/chromedriver" --version >&2 || true
echo "$dest/$CHROME_BIN $dest/$DRIVER/chromedriver"
