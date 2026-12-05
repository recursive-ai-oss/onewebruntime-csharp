#!/bin/sh
# Builds the directory Chrome serves for the material trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder>
# The npm packages come from the archive the build embedded (the same bytes the window serves), the page's own files from
# samples/MaterialApp.Elements and the window's markup and style sheet from samples/MaterialApp: the page is the markup the window's OneUI
# component writes, as plain HTML (bindings and handlers removed, the handlers the component has in C# written in script).
set -eu
npm_dir=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/MaterialApp.Elements
shell=$here/../../../samples/MaterialApp
mkdir -p "$out/app"
python3 - "$npm_dir/assets.zip" "$out" <<'PY'
import sys, zipfile
zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])
PY
cp "$sample"/js/app/*.js "$out/app/"
python3 - "$here/index.template.html" "$out" "$sample" "$shell" <<'PY'
import sys, os, re
template, out, sample, shell = sys.argv[1:5]
html = open(template, encoding="utf-8").read()
importmap = open(os.path.join(out, "_npm", "importmap.json"), encoding="utf-8").read()
css = open(os.path.join(shell, "Shell.css"), encoding="utf-8").read()
facts = open(os.path.join(sample, "js", "app", "facts.js"), encoding="utf-8").read()
markup = open(os.path.join(shell, "Shell.html"), encoding="utf-8").read()
markup = re.sub(r' ref="\{[A-Za-z]+\}"', '', markup)
markup = re.sub(r' on:[a-z-]+="[A-Za-z]+"', '', markup)
markup = markup.replace('size="{SmallFab}"', 'size="small"').replace('{Status}', 'ready')
html = html.replace("/*FACTS*/", facts).replace("/*IMPORTMAP*/", importmap).replace("/*SHELL-CSS*/", css).replace("/*SHELL-HTML*/", markup)
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/trace.json" > "$out/trace.json"
