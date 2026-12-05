# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Repository skeleton: the four packages, the Web IDL tool, tests, fuzz and benchmark projects, and the NativeAOT and browser-wasm smoke apps.
- `RecursiveAI.OneWebRuntime.Build`: `<JsPackage>` items (and an existing `package.json`) are resolved from the npm registry at build time with a deterministic lock file, integrity-checked tarballs, CommonJS to ES module conversion, an import map with scopes and an embedded asset archive; offline and locked modes; declaration files and custom-elements manifests extracted for the proxy generator (see `docs/npm-build.md`).
- `RecursiveAI.OneWebRuntime.Assets.EmbeddedAssetArchive`: reads the embedded archive so a host can serve the packages and the import map.
