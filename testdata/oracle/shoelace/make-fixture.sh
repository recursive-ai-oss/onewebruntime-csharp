#!/bin/sh
# Builds the directory Chrome serves for the shoelace trace from the sample's build output:
#   make-fixture.sh <owr-npm folder of the sample build (obj/.../owr-npm)> <out folder>
# The npm packages come from the archive the build embedded (the same bytes the window serves), the page's own files from
# samples/ShoelaceApp.Elements; the page body is the window's markup (samples/ShoelaceApp/Shell.html) turned into plain HTML: component
# expressions become their attribute values and the C# handlers become the same few lines of script.
set -eu
npm_dir=$1
out=$2
here=$(cd "$(dirname "$0")" && pwd)
sample=$here/../../../samples/ShoelaceApp.Elements
shell=$here/../../../samples/ShoelaceApp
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
body = open(os.path.join(shell, "Shell.html"), encoding="utf-8").read()
# Markup -> HTML: drop element references and C# event handlers, resolve the shell's enum members to their attribute values.
values = {"SlSubmit": "submit", "SlPlain": "button", "SlPrimary": "primary", "SlSuccess": "success",
          "WaSubmit": "submit", "WaBrand": "brand", "WaSuccess": "success", "Status": "ready"}
body = re.sub(r'\s+ref="\{[^}]*\}"', "", body)
body = re.sub(r'\s+on:[a-z-]+="[^"]*"', "", body)
body = re.sub(r'"\{(\w+)\}"', lambda m: '"' + values[m.group(1)] + '"', body)
body = re.sub(r"\{Status\}", "ready", body)
html = (html.replace("/*FACTS*/", facts).replace("/*IMPORTMAP*/", importmap).replace("/*SHELL-CSS*/", css).replace("<!--BODY-->", body))
open(os.path.join(out, "index.html"), "w", encoding="utf-8").write(html)
PY
sed 's/"root": "fixture"/"root": "."/' "$here/trace.json" > "$out/trace.json"
