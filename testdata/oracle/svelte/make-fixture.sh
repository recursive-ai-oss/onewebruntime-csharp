#!/bin/sh
# Builds the directory Chrome serves for the svelte trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder>
# The npm packages come from the archive the build embedded (the same bytes the window serves), the components are what the build's
# Svelte compile step wrote (the window serves the same files), the page's own plain files come from samples/SvelteApp.Elements and the
# shell's style sheet from samples/SvelteApp; the page is the markup the window's OneUI component writes, as plain HTML.
set -eu
npm_dir=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/SvelteApp.Elements
shell=$here/../../../samples/SvelteApp
mkdir -p "$out/app"
python3 - "$npm_dir/assets.zip" "$out" <<'PY'
import sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
z.extractall(sys.argv[2])
PY
cp "$sample"/js/app/*.json "$out/app/"
for f in "$sample"/js/app/*.js; do
  case $f in
    *.svelte.js) cp "$npm_dir/svelte/served/app/$(basename "$f")" "$out/app/" ;;   # a rune module is served compiled
    *) cp "$f" "$out/app/" ;;
  esac
done
cp "$npm_dir"/svelte/served/app/*.svelte "$out/app/"
python3 - "$here/index.template.html" "$out" "$sample" "$shell" <<'PY'
import sys, os, json
template, out, sample, shell = sys.argv[1:5]
html = open(template, encoding="utf-8").read()
importmap = json.load(open(os.path.join(out, "_npm", "importmap.json"), encoding="utf-8"))
# The page's own module name, as the sample's window maps it.
importmap.setdefault("imports", {})["owr-svelte-app"] = "/app/exports.js"
css = open(os.path.join(shell, "Shell.css"), encoding="utf-8").read()
facts = open(os.path.join(sample, "js", "app", "facts.js"), encoding="utf-8").read()
html = html.replace("/*FACTS*/", facts).replace("/*IMPORTMAP*/", json.dumps(importmap)).replace("/*SHELL-CSS*/", css)
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/trace.json" > "$out/trace.json"
