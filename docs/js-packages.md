# JavaScript packages at build time

`RecursiveAI.OneWebRuntime.Build` resolves npm packages while the project builds. There is no Node.js at build time or at run time: the package step talks to the npm registry itself, checks integrity, converts CommonJS to ES modules, writes an import map and embeds the files in the assembly. This page is the item schema the step reads and the outputs it promises.

## Items

```xml
<ItemGroup>
  <JsPackage Include="lit" Version="3.2.1" />
  <JsPackage Include="@shoelace-style/shoelace" Version="2.20.1" Entry="dist/shoelace.js" />
  <JsPackage Include="chart.js" Version="4.4.7" Assets="dist/**/*.js;dist/**/*.css" />
</ItemGroup>
```

| Metadata | Meaning | Default |
|---|---|---|
| `Include` | The package name as in `package.json` (scoped names allowed). | required |
| `Version` | An exact version or a semver range (npm semantics). A range resolves to the highest matching published version and is recorded in the lockfile. | `latest` is **not** accepted; a version is required |
| `Entry` | The module the import map's bare specifier maps to, relative to the package root. | the package's `exports["."]` with the `import`, `browser` or `default` condition, else `module`, else `main` |
| `Assets` | Extra files of the package to embed (globs, `;`-separated). | none |
| `Condition` | Extra export conditions to prefer, `;`-separated. | none |
| `Dev` | `true` keeps the package out of the shipped assembly (types only). | `false` |

Dependencies of a package are resolved transitively with npm's rules and embedded with it.

### Existing files

If the project folder has a `package.json`, its `dependencies` are read as `JsPackage` items (an item with the same name wins). A `package-lock.json` (lockfile version 2 or 3) is honoured: a locked version and its `integrity` are used as they are and the registry is not asked to choose. With no lockfile, the step writes `obj/…/onewebruntime.lock.json` beside the intermediate files with every resolved name, version, tarball URL and integrity so a build can be repeated. `<JsLockFile>` names a lockfile to read and write instead.

## Properties

| Property | Meaning | Default |
|---|---|---|
| `JsRegistry` | The registry base URL. | `https://registry.npmjs.org/` |
| `JsOffline` | Fail instead of fetching; every package must be in the cache or the lockfile. | `false` |
| `JsCacheDirectory` | Where tarballs are cached by integrity. | a folder under the user's NuGet cache location |
| `JsEmbedAs` | `Resource` embeds files as assembly resources. | `Resource` |

## What is checked

- Every tarball's `integrity` (SRI, sha512 preferred) is compared with the registry's `dist.integrity` before extraction. A mismatch fails the build with the package, the expected and actual values.
- Tarball extraction rejects absolute paths, `..` segments and links that leave the package folder, and bounds the number of entries, the size of each entry and the total size.
- `package.json` is parsed with bounded depth and size; unknown fields are ignored.

## Outputs

- **ES modules.** ES module packages are embedded as they are. CommonJS packages are converted to ES modules by a static wrapper: each `require("x")` of a literal specifier becomes an import, `module.exports` and `exports` become the default export and, where statically determinable, named exports. A package with a dynamic `require` or other forms the converter cannot analyse fails the build with `OWB…` diagnostics naming the file and line.
- **Import map.** An import map (Import Maps specification) maps each package name, and each of its `exports` subpaths, to the embedded file's URL, with `scopes` for nested versions of a dependency. It is an embedded resource, registered by the document before its first module script.
- **Assets.** Embedded files are served through the host's resolver under a fixed URL prefix, never read from the disk at run time.
- **Proxies.** The `.Generators` analyzer is given each package's `.d.ts` and `custom-elements.json` as additional files, so typed C# proxies come out of the same build ([proxies.md](proxies.md)).

## Diagnostics

Ids are `OWB` plus four digits. Each is an error that says what failed and what to change: package or version not found; no version matches the range; integrity mismatch; tarball entry rejected; `package.json` invalid; unsupported lockfile version; CommonJS construct not convertible; offline and not cached.
