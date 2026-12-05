#!/bin/sh
# Builds the directory Chrome serves for the js-components trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder>
# The npm packages come from the archive the build embedded (the same bytes the window serves), the page's own files from samples/JsComponents.Elements
# and the shell's style sheet from samples/JsComponents; the stage is the markup the window's OneUI component writes, as plain HTML.
set -eu
npm_dir=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/JsComponents.Elements
shell=$here/../../../samples/JsComponents
mkdir -p "$out/app"
python3 - "$npm_dir/assets.zip" "$out" <<'PY'
import sys, zipfile
z = zipfile.ZipFile(sys.argv[1])
z.extractall(sys.argv[2])
PY
cp "$here/record.js" "$out/"
cp "$sample/js/main.js" "$sample/js/counter-card.js" "$out/app/"
python3 - "$here/index.template.html" "$out" "$sample" "$shell" <<'PY'
import sys, os
template, out, sample, shell = sys.argv[1:5]
html = open(template, encoding="utf-8").read()
importmap = open(os.path.join(out, "_npm", "importmap.json"), encoding="utf-8").read()
stage = open(os.path.join(os.path.dirname(template), "stage.html"), encoding="utf-8").read()
css = open(os.path.join(shell, "Shell.css"), encoding="utf-8").read()
facts = open(os.path.join(sample, "js", "facts.js"), encoding="utf-8").read()
html = html.replace("/*FACTS*/", facts).replace("/*RECORD*/", open(os.path.join(os.path.dirname(template), "record.js"), encoding="utf-8").read()).replace("/*IMPORTMAP*/", importmap).replace("/*SHELL-CSS*/", css).replace("<!--STAGE-->", stage)
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/trace.json" > "$out/trace.json"
