#!/usr/bin/env bash
# Re-fetches the Web IDL snapshot from the npm package @webref/idl at an exact version and
# writes it to idl/. The tarball is checked against the integrity value the npm registry
# publishes for that version before anything is extracted.
#
#   tools/fetch-idl.sh [version]        (default: the version in idl/manifest.json)
#
# Needs curl, openssl, tar and python3. Nothing from the package other than the .idl files
# is kept; the licence text is committed as idl/LICENSE-webref.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
out="$root/idl"
version="${1:-}"
if [ -z "$version" ]; then
  version="$(python3 -c "import json,sys; print(json.load(open(sys.argv[1]))['version'])" "$out/manifest.json")"
fi

work="$(mktemp -d)"
trap 'rm -rf -- "$work"' EXIT

meta="$work/meta.json"
curl -fsS "https://registry.npmjs.org/@webref/idl/$version" -o "$meta"
read -r tarball integrity < <(python3 -c "import json,sys; d=json.load(open(sys.argv[1]))['dist']; print(d['tarball'], d['integrity'])" "$meta")

curl -fsS "$tarball" -o "$work/idl.tgz"
actual="sha512-$(openssl dgst -sha512 -binary "$work/idl.tgz" | openssl base64 -A)"
if [ "$actual" != "$integrity" ]; then
  echo "integrity mismatch: registry says $integrity, downloaded file is $actual" >&2
  exit 1
fi
sha256="$(sha256sum "$work/idl.tgz" | cut -d' ' -f1)"

mkdir "$work/x"
tar -xzf "$work/idl.tgz" -C "$work/x" --no-same-owner
pkg="$work/x/package"

mkdir -p "$out"
find "$out" -maxdepth 1 -name '*.idl' ! -name nonstandard.idl ! -name '*-stand-in.idl' -type f -delete
cp "$pkg"/*.idl "$out/"

python3 - "$out" "$version" "$tarball" "$integrity" "$sha256" <<'PY'
import hashlib, json, os, sys
out, version, tarball, integrity, sha256 = sys.argv[1:6]
files = {}
for name in sorted(os.listdir(out)):
    if name.endswith('.idl'):
        files[name] = hashlib.sha256(open(os.path.join(out, name), 'rb').read()).hexdigest()
manifest = {
    'package': '@webref/idl',
    'version': version,
    'license': 'MIT',
    'tarball': tarball,
    'integrity': integrity,
    'tarballSha256': sha256,
    'files': files,
}
with open(os.path.join(out, 'manifest.json'), 'w', newline='\n') as f:
    json.dump(manifest, f, indent=2)
    f.write('\n')
PY
echo "idl/: $(ls "$out"/*.idl | wc -l) files from @webref/idl $version"
