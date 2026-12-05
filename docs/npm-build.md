# npm at build time

`RecursiveAI.OneWebRuntime.Build` turns npm packages into ES modules, an import map and embedded assets while the project builds. There is no Node.js at build time or run time: the registry is read over HTTPS, tarballs are verified and unpacked in memory, and CommonJS is converted with OneEcma's parser.

## Using it

```xml
<ItemGroup>
  <JsPackage Include="lit" Version="3.3.3" />
  <JsPackage Include="@shoelace-style/shoelace" Version="^2.20.0" />
</ItemGroup>
```

`Include` is the package name, `Version` an npm range or a dist-tag (`latest`). An existing `package.json` next to the project is read as well: its `dependencies` and `optionalDependencies` are requested too, and a `JsPackage` item wins over the same name there. Each requested package is a *root*: everything it exports can be imported by the app. Dependencies are followed from the roots.

`dotnet build` then:

1. resolves the roots and their dependencies (or reads `onewebruntime.lock.json` when it still covers the request);
2. fetches each tarball into the cache, verifies it against the registry's `dist.integrity` and unpacks it in memory;
3. emits every module and asset the roots can reach, converting CommonJS to ES modules;
4. writes the import map and packs everything into one archive, embedded in the assembly as the resource `RecursiveAI.OneWebRuntime.Assets/npm.zip`.

### Properties

| Property | Default | Meaning |
|---|---|---|
| `JsPackageLockFile` | `$(MSBuildProjectDirectory)/onewebruntime.lock.json` | The lock file. Commit it. |
| `JsPackageJson` | `package.json` next to the project, if there is one | An existing manifest to read dependencies from. |
| `JsPackageEnvironment` | `production` for `Release`, else `development` | Value substituted for `process.env.NODE_ENV`, and the `development`/`production` export condition. |
| `JsPackageOffline` | `false` | Fetch nothing; the lock file and the cache must hold everything. A miss is error `OWRN011`. |
| `JsPackageLocked` | `false` | A lock file that does not cover the request is error `OWRN061` instead of being rewritten (for CI). |
| `JsPackageRegistry` | `https://registry.npmjs.org/` | Registry base URL. |
| `JsPackageCache` | `$ONEWEBRUNTIME_NPM_CACHE`, else the per-user application-data folder | Cache of registry metadata and tarballs, shared by all projects. |
| `JsPackageBasePath` | `/_npm/` | URL path the packages are served under (leading and trailing slash). |

The step is incremental: it runs again only when the project file, `package.json`, the lock file or the task assembly changed.

### Outputs

In `$(IntermediateOutputPath)owr-npm/`:

- `assets.zip`: the archive (below), embedded into the assembly;
- `importmap.json`: the import map, also inside the archive;
- `packages.json`: an index of every resolved package: name, version, whether it is a root, its `types` entry, its `customElements` manifest path and the declaration files extracted for it;
- `types/<name>@<version>/…`: every `.d.ts`/`.d.mts`/`.d.cts`, every `custom-elements.json` and the `package.json` of each package, at the paths they have in the package.

Items for the next build step (the proxy generator reads these):

| Item | Contents |
|---|---|
| `JsPackageDeclaration` | the extracted declaration files |
| `JsPackageManifest` | the extracted `custom-elements.json` files |
| `JsPackageIndex` | `packages.json` |
| `JsPackageImportMap` | `importmap.json` |

Outputs are deterministic: the same lock file and cache give byte-identical archives, import maps and indexes, online or offline.

## Resolution

- **Registry.** Metadata comes from `GET /{name}` with the abbreviated-metadata media type; scoped names are requested as `@scope%2fname`. A response must be valid UTF-8 JSON and at most 128 MiB.
- **Ranges** follow the npm semver grammar: comparators, hyphen ranges, x-ranges, tilde, caret and `||`. A prerelease satisfies a range only when a comparator of the same set names a prerelease of the same `major.minor.patch`. A dist-tag is accepted where a range is expected.
- **Choice.** For a request: reuse a version already chosen for that package when it satisfies; else the version already in the lock file when it satisfies; else `latest` when it satisfies; else the highest satisfying version. Requests are processed breadth first in name order, so the result is deterministic. Ranges that overlap share one copy; ranges that conflict get one copy each, and the import map's scopes tell each importer which copy it gets.
- **Dependencies.** `dependencies`, required `peerDependencies` and `optionalDependencies` are followed. An optional peer is linked only to a copy something else already needs. An optional dependency that is missing or has `os`/`cpu` restrictions is skipped (`OWRN014`, warning). Git, file, URL and `workspace:` specs are not supported (`OWRN013`).
- **Hoisting.** A module may import a package it does not declare when that package is one of the roots (as a flat `node_modules` would allow): peer-style imports work for the packages the app asked for.
- **Compared with `npm`.** For the six corpus roots, `npm install --package-lock-only` and this step choose the same 23 packages with the same integrity values.

### Lock file

`onewebruntime.lock.json`, version 1, written with sorted keys, two-space indentation and `\n` newlines:

```json
{
  "lockfileVersion": 1,
  "roots": { "lit": { "range": "3.3.3", "version": "3.3.3" } },
  "packages": {
    "lit@3.3.3": {
      "resolved": "https://registry.npmjs.org/lit/-/lit-3.3.3.tgz",
      "integrity": "sha512-…",
      "dependencies": { "@lit/reactive-element": "2.1.2", "lit-html": "3.3.3" }
    }
  }
}
```

`roots` records the request, `packages` the graph: each key is `name@version` and `dependencies` maps a dependency name to the locked version this package uses. The file is used as it is when its roots equal the request and every link points at a package in the file; otherwise the request is re-resolved, preferring locked versions that still satisfy. A file that cannot be read is replaced with a warning (`OWRN060`).

### Integrity and tarballs

- Every tarball, fresh or from the cache, is checked against the SRI string in the lock file (`sha512`, `sha384` or `sha256`; the strongest listed decides). SHA-1 alone is not accepted: a version without `dist.integrity` is an error (`OWRN021`). A mismatch is `OWRN020`; a cache entry that fails is deleted.
- The cache stores tarballs under a hash of their integrity string and metadata as fetched. Nothing from a tarball is used before it verifies.
- Tarballs are read with `GZipStream` and `TarReader` into memory. The first path segment (`package/`) is removed. Entries with an absolute path, a drive prefix, a backslash, an empty, `.` or `..` segment, or a NUL are rejected, and so is a symbolic or hard link whose target leaves the package (`OWRN030`). Links that stay inside the package are dropped; links are never created. Limits: 100,000 entries, 256 MiB per file, 1 GiB in total, 512 MiB per download (`OWRN031`).
- Files written to disk are only the declaration files and manifests under `types/`, at paths that were checked and are re-checked against the output directory.

## Which files are emitted

Starting points are the files each root exports. For a root with `exports`, every subpath is expanded (patterns against the package's file list) using the browser conditions; for one without, the `browser`/`module`/`main` entry plus every `.js`, `.mjs`, `.cjs`, `.json` and `.css` file, and the prefix `name/` maps to the package directory. From each file, the build follows static imports, literal dynamic `import()`, literal `require()`, `new URL("./file", import.meta.url)` and CSS `@import`/`url()` that name a file in the package or a dependency. Nothing else is emitted. Declarations (`.d.ts`), source maps and markdown are never emitted.

### Conditions

`exports` and `imports` follow the Node.js package documentation: the first key of a condition object that is active (or `default`) wins; `null` blocks; arrays try each; `*` patterns match by longest prefix. Active conditions: `browser`, `import`, `module` and the environment (`development` or `production`). When a subpath does not resolve with those, `require` replaces `import`, so CommonJS-only packages work. Without `exports` the entry is, in order, the string form of `browser`, `module`, `main`, then `index`; the object form of `browser` replaces files or modules (`false` maps to an empty module).

## CommonJS to ES modules

A `.js` file is an ES module when it parses as one and has import/export declarations or `import.meta` (or when its package says `"type": "module"`); `.mjs` is always one and `.cjs` never. Everything else is converted. The output has this shape (abridged):

```js
import * as __owr_r0 from "./cjs/react.development.js";
const __owr_req = (n) => ("__owr_exports" in n ? n.__owr_exports : n);
…
const module = { exports: {} };
const exports = module.exports;
(function () { /* the original file, with require("./cjs/…") replaced by __owr_req(__owr_r0) */ }).call(exports);
const __owr_m = module.exports;
export default (__owr_m.__esModule === true && "default" in __owr_m) ? __owr_m.default : __owr_m;
const __owr_n0 = __owr_m["createElement"]; …
export { __owr_n0 as createElement, …, __owr_m as __owr_exports };
```

- **Default export.** `module.exports`, or its `default` when it sets `__esModule` (the convention bundlers use for browsers).
- **Named exports** are found statically: `exports.x =`, `module.exports.x =`, `this.x =` at the top level, `Object.defineProperty(exports, "x", …)`, `module.exports = { a, b }` (including spreads of `require`), `Object.assign(exports, …)`, `__exportStar(require("y"), exports)` and similar helpers, `Object.keys(_y).forEach(… exports …)`, the `0 && (module.exports = { … })` annotation, and `module.exports = require("y")`, which takes the names of `y`. They are values captured once after the module body ran, not live bindings.
- **`require` of a file or package** becomes a hoisted `import`, so the dependency runs before the importer rather than at the call. `require` of a JSON file becomes a small module (`<file>.json.owr.js`) exporting the parsed value. A relative `require` is resolved at build time with Node's file lookup (extensions, directory index, nested `package.json` `main`) and the `browser` file map.
- **`process.env.NODE_ENV`** is replaced by `"development"` or `"production"` in every module, and `if`, `?:`, `&&` and `||` whose test it decides are reduced to the live branch, repeatedly, so the dead branch's `require` calls are never emitted. That is how `react` loads `react.development.js` or `react.production.js`, not both.
- **Not supported, reported as diagnostics:** `require(expression)` (`OWRN040`; the call throws `MODULE_NOT_FOUND` when run), a `require` of a file or package that is missing (`OWRN042`), and Node.js built-ins (`OWRN043`, informational; the call throws). A file that parses neither as a module nor as a script is embedded unchanged with `OWRN041`. A `require` inside a function that declares its own `require` is left alone.
- **Known limits.** CommonJS require cycles do not work (a cycle reaches the other module before it has run, and the binding is in its temporal dead zone). Sloppy-mode-only code in a converted file (assigning an undeclared variable, `with`) behaves as in strict mode, because a module is strict. Bindings of `export *`-style re-exports are not live.

## Import map and archive layout

The import map is the one defined by HTML ("import maps"): `imports` for the roots, `scopes` for each package's own bare specifiers. All URLs are root-relative paths under the base path.

```json
{
  "imports": {
    "lit": "/_npm/lit@3.3.3/index.js",
    "lit/decorators.js": "/_npm/lit@3.3.3/decorators.js",
    "legacy-pkg/": "/_npm/legacy-pkg@1.0.0/"
  },
  "scopes": {
    "/_npm/lit@3.3.3/": { "lit-html": "/_npm/lit-html@3.3.3/lit-html.js", "@lit/reactive-element": "/_npm/@lit/reactive-element@2.1.2/reactive-element.js" }
  }
}
```

- A root with `exports` gets one exact entry per exported subpath (`name` for `.`, `name/sub` for `./sub`). A root without `exports` gets `name` and the prefix `name/`.
- A package's scope (`/_npm/<name>@<version>/`) holds one entry for each bare specifier that appears in its emitted files, spelled as written (including subpaths), pointing at the file the dependency's `exports` select. Two copies of one package therefore coexist, each seen only by its importers.
- Relative specifiers need no entry; extensionless or directory ones in ES modules are rewritten to the exact file.

The archive (`assets.zip`, deflate, entries in ordinal order, fixed timestamps) holds, with no leading slash:

- `_npm/importmap.json`;
- `_npm/<name>@<version>/<path in package>` for each emitted file, JavaScript already converted;
- `_npm/_owr/empty.js` when a `browser` map sent a module to `false`.

URL path and archive entry name are the same string, so serving a request is a lookup.

### Serving it from the runtime

`RecursiveAI.OneWebRuntime.Assets.EmbeddedAssetArchive` reads the embedded resource:

```csharp
var assets = EmbeddedAssetArchive.FromAssembly(typeof(App).Assembly);
string importMap = assets.ImportMapJson;                   // give it to the module loader
if (assets.TryGet(request.Url, out EmbeddedAsset file))    // answer a request for /_npm/…
{
    // file.ContentType, file.Content / file.OpenRead()
}
```

`TryGet` ignores query and fragment, decodes percent-escapes and refuses paths that contain `..`, a backslash or a NUL. A host's resource resolver answers requests under `BasePath` from it and forwards the rest. The archive is bounded on open (entry count and size).

## Diagnostics

| Code | Severity | Meaning |
|---|---|---|
| `OWRN001` | error | Invalid request: no packages, bad name, bad base path or environment. |
| `OWRN002` | error | A `package.json` is missing, not UTF-8 or not valid JSON. |
| `OWRN010` | error | The registry could not be reached or answered with invalid data. |
| `OWRN011` | error | Offline mode and the cache lacks metadata or a tarball. |
| `OWRN012` | error | No such package, or no version satisfies the range. |
| `OWRN013` | error | A dependency spec that is not a registry version or tag (git, file, URL, workspace). |
| `OWRN014` | warning | An optional dependency was skipped (missing or platform-specific). |
| `OWRN020` | error | A tarball does not match its integrity value. |
| `OWRN021` | error | A version has no tarball URL or no `sha512`/`sha256` integrity. |
| `OWRN030` | error | A tarball entry or link escapes the package. |
| `OWRN031` | error | A size or count limit was exceeded, or the tarball is not valid. |
| `OWRN040` | warning | `require` with a non-literal argument. |
| `OWRN041` | warning | A file does not parse and is embedded unchanged. |
| `OWRN042` | warning | An import or `require` cannot be resolved. |
| `OWRN043` | info | A Node.js built-in is required; it throws when run. |
| `OWRN050` | warning | A specifier is not exported by the package for the browser conditions. |
| `OWRN051` | error | The `Entry` of a `JsPackage` item is not a file of the package. |
| `OWRN052` | error | An `Assets` pattern of a `JsPackage` item matches no file of the package. |
| `OWRN060` | warning | The lock file could not be used and was regenerated. |
| `OWRN061` | error | Locked mode and the lock file does not cover the request. |

## Svelte components

Svelte components are source that needs compiling, and there is no Node. The build compiles them with Svelte's own compiler (`svelte/compiler`), which runs on OneEcma, read out of the same archive the `svelte` package was embedded in:

```xml
<ItemGroup>
  <JsPackage Include="svelte" Version="5.60.2" />
  <SvelteComponent Include="js/app/**/*.svelte" Exclude="js/app/Ticker.svelte" />
  <SvelteComponent Include="js/app/Ticker.svelte" CustomElement="true" />
  <SvelteComponent Include="js/app/**/*.svelte.js" />    <!-- rune modules: compiled with compileModule -->
</ItemGroup>
```

- A component is served as `app/<Name>.svelte` (content type `text/javascript`), so `import App from "./App.svelte"` works as written; a rune module keeps its name.
- Metadata: `CustomElement` (a custom element; the component must have `<svelte:options customElement="tag" />`), `Dev`, `Runes`, `Namespace`. `SvelteDev` (default: true when `JsPackageEnvironment` is `development`) turns on the compiler's development checks.
- Output is cached by the hash of the source, the compiler version and the script that drives it, under `owr-npm/svelte/`; the first compile of a build loads the compiler (about a second), each component then takes tens of milliseconds.
- For each custom-element component the step also writes a `custom-elements.json`, a declaration file and a package index (tag, props from `$props()`, exported functions, `new CustomEvent` names), so the generator makes a typed element proxy without a hand-written manifest.
- The compiler is part of the `svelte` package and is embedded with it (about 2.6 MB of JavaScript the page never loads).

| Code | Severity | Meaning |
|---|---|---|
| `OWRS001` | error | The build has no `svelte` package: add a `JsPackage` item. |
| `OWRS002` | error | The build task assembly lacks its Svelte entry script. |
| `OWRS100` | warning | A compiler warning (its own code and message follow). |
| `OWRS101` | error | The compiler rejected the source (its code and message follow, at the source position). |
| `OWRS102` | error | `CustomElement` is set but the component has no `<svelte:options customElement="tag" />`. |

## Trying it

`tests/NpmSample` asks for lit, react, react-dom, Shoelace, date-fns and zod. It is not in the solution because it needs the registry on a cold cache:

```
dotnet build tests/NpmSample
```

The tests with the registry (`CorpusTests`) run when `OWR_NPM_LIVE` is set.

## Serving the modules from a web app

In a `Microsoft.NET.Sdk.WebAssembly` app, mark the reference of the library that holds the `<JsPackage>` items: `<ProjectReference Include="../Elements/Elements.csproj" OwrNpmAssets="true" />`. The target `OwrWebAssets` unpacks that library's `assets.zip` (`ExtractWebAssets`: absolute paths, backslashes, `..` segments and more than 200,000 entries or 1 GiB are errors) under `obj/.../owr-web/` and defines every file as a static web asset at its archive path (`_npm/...`), plus `_npm/importmap.js`. Load it before the first module script: `<script src="./_npm/importmap.js"></script>`. One library per app.
