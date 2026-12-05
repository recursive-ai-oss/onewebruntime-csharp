#!/bin/sh
# Builds the directory Chrome serves for the router trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder>
# The npm packages come from the archive the build embedded (the same bytes the window serves), the page's own files from
# samples/RouterApp.Elements and the shell's style sheet from samples/RouterApp; the page is the markup the window's OneUI component writes, as plain HTML.
set -eu
npm_dir=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/RouterApp.Elements
shell=$here/../../../samples/RouterApp
mkdir -p "$out/app"
python3 - "$npm_dir/assets.zip" "$out" <<'PY'
import sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
z.extractall(sys.argv[2])
PY
cp "$sample"/js/app/*.js "$sample"/js/app/*.json "$sample"/js/app/*.css "$out/app/"
python3 - "$here/index.template.html" "$out" "$sample" "$shell" <<'PY'
import sys, os, json
template, out, sample, shell = sys.argv[1:5]
html = open(template, encoding="utf-8").read()
importmap = json.load(open(os.path.join(out, "_npm", "importmap.json"), encoding="utf-8"))
# The page's own module name, as the sample's window maps it.
importmap.setdefault("imports", {})["owr-router-app"] = "/app/router.js"
css = open(os.path.join(shell, "Shell.css"), encoding="utf-8").read()
facts = open(os.path.join(sample, "js", "app", "facts.js"), encoding="utf-8").read()
html = html.replace("/*FACTS*/", facts).replace("/*IMPORTMAP*/", json.dumps(importmap)).replace("/*SHELL-CSS*/", css)
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/trace.json" > "$out/trace.json"
