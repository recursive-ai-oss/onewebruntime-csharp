#!/bin/sh
# Fetches the Unicode and Encoding Standard data files the generator reads into the directory given as $1.
set -eu
dest=${1:?usage: fetch-data.sh <dir>}
mkdir -p "$dest"
cd "$dest"
for u in \
  https://www.unicode.org/Public/idna/latest/IdnaMappingTable.txt \
  https://www.unicode.org/Public/UCD/latest/ucd/UnicodeData.txt \
  https://www.unicode.org/Public/UCD/latest/ucd/DerivedNormalizationProps.txt \
  https://www.unicode.org/Public/UCD/latest/ucd/extracted/DerivedJoiningType.txt \
  https://www.unicode.org/Public/UCD/latest/ucd/extracted/DerivedBidiClass.txt \
  https://www.unicode.org/Public/UCD/latest/ucd/extracted/DerivedCombiningClass.txt \
  https://encoding.spec.whatwg.org/indexes.json; do
  curl -sSfLO "$u"
done
sha256sum IdnaMappingTable.txt UnicodeData.txt DerivedNormalizationProps.txt DerivedJoiningType.txt DerivedBidiClass.txt DerivedCombiningClass.txt indexes.json
