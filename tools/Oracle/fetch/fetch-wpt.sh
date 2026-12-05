#!/usr/bin/env bash
# Fetches web-platform-tests at the pinned revision into $ONEWEBRUNTIME_HOME/wpt/<revision>/: the directories named on
# the command line plus the harness and its support files (resources/, common/, LICENSE.md, interfaces/).
# The revision is one the family shares, so floors compare across libraries. The checkout is a cache, never committed;
# its licence (3-clause BSD) is in LICENSE.md inside it. css/support is always fetched: the css/ tests load their selector and value helpers from it. Re-running with more directories adds them.
# Usage: fetch-wpt.sh [dir ...]      default: dom/nodes shadow-dom      prints the checkout path.
set -euo pipefail
export LC_ALL=C  # comm and sort must agree on order; locale collation put xhr/formdata before xhr and broke the comparison
REVISION=ffc4686d117de150daf1287809302e3edea82dc6
home="${ONEWEBRUNTIME_HOME:-$HOME/onewebruntime}"
dest="$home/wpt/$REVISION"
dirs=("$@"); [ ${#dirs[@]} -gt 0 ] || dirs=(dom/nodes shadow-dom)
wanted=$(printf '%s\n' "${dirs[@]}" | sed 's#/*$##' | sort -u)
have=""; [ -f "$dest/.complete" ] && have=$(cat "$dest/.complete")
missing=$(comm -23 <(printf '%s\n' "$wanted") <(printf '%s\n' "$have" | sort -u) | grep . || true)
if [ -z "$missing" ]; then echo "$dest"; exit 0; fi
all=$(printf '%s\n%s\n' "$wanted" "$have" | grep . | sort -u)
patterns=('*/LICENSE.md' '*/resources' '*/common' '*/interfaces' '*/html/resources' '*/wai-aria/scripts' '*/dom/common.js' '*/dom/constants.js' '*/css/support')
while read -r d; do patterns+=("*/$d"); done <<< "$all"
part="$dest.partial"
rm -rf -- "$part"; mkdir -p "$part"
if tar --version 2>/dev/null | grep -qi bsdtar; then
  # bsdtar (macOS): --include patterns, matched against the full member name
  inc=(--include "wpt-$REVISION/LICENSE.md" --include "wpt-$REVISION/resources/*" --include "wpt-$REVISION/common/*" --include "wpt-$REVISION/interfaces/*" --include "wpt-$REVISION/html/resources/*" --include "wpt-$REVISION/wai-aria/scripts/*" --include "wpt-$REVISION/dom/common.js" --include "wpt-$REVISION/dom/constants.js" --include "wpt-$REVISION/css/support/*")
  while read -r d; do inc+=(--include "wpt-$REVISION/$d/*"); done <<< "$all"
  curl -fsSL --retry 3 "https://codeload.github.com/web-platform-tests/wpt/tar.gz/$REVISION" |
    tar -xz --strip-components=1 -C "$part" "${inc[@]}"
else
  curl -fsSL --retry 3 "https://codeload.github.com/web-platform-tests/wpt/tar.gz/$REVISION" |
    tar -xz --strip-components=1 -C "$part" --wildcards --no-wildcards-match-slash "${patterns[@]}"
fi
rm -rf -- "$dest"; mv "$part" "$dest"
printf '%s\n' "$all" > "$dest/.complete"
echo "$dest"
