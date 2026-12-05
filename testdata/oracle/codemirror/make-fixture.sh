#!/bin/sh
# Builds the directory Chrome serves for the codemirror trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder> [trace file in this folder, default trace.json]
# CodeMirror comes from the archive the build embedded (the same bytes the window serves), the page's own files from samples/EditorApp.Elements
# and the shell's style sheet from samples/EditorApp; the page is the markup the window's OneUI component writes, as plain HTML.
set -eu
npm_dir=$1
out=$2
trace=${3:-trace.json}
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/EditorApp.Elements
shell=$here/../../../samples/EditorApp
mkdir -p "$out/app"
python3 - "$npm_dir/assets.zip" "$out" <<'PY'
import sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
z.extractall(sys.argv[2])
PY
cp "$sample"/js/app/*.js "$out/app/"
python3 - "$here/index.template.html" "$out" "$shell" <<'PY'
import sys, os, json
template, out, shell = sys.argv[1:4]
html = open(template, encoding="utf-8").read()
importmap = json.load(open(os.path.join(out, "_npm", "importmap.json"), encoding="utf-8"))
css = open(os.path.join(shell, "Shell.css"), encoding="utf-8").read()
html = html.replace("/*IMPORTMAP*/", json.dumps(importmap)).replace("/*SHELL-CSS*/", css)
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/$trace" > "$out/trace.json"
