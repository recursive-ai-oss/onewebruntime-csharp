Box geometry of every element of the component pages (`shoelace1`, `shoelace2`, `lit` of the component harness), in Chrome and in our engine, compared in document order. The first element whose box differs is usually the cause of a shift further down the page.

```
site=<the harness's site directory>            # holds shoelace1.html, shoelace2.html, lit.html and their bundles
cp testdata/oracle/components-geometry/*.trace.json $site/
dotnet Oracle.dll trace run --trace $site/shoelace2.trace.json --out chrome   [chrome options]
dotnet Oracle.dll trace run --trace $site/shoelace2.trace.json --out ours --engine owr
python3 testdata/oracle/components-geometry/compare-geometry.py chrome/geometry-shoelace2.log.json ours/geometry-shoelace2.log.json
```

`--engine owr` lays out with hidden scrollbars, as Chrome run headless does.
