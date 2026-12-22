# Third-party notices

This library has no runtime dependency beyond the .NET base class library and other Recursive AI libraries.

Third-party material that is vendored into this repository is listed here with its licence.

## Web IDL snapshot (`idl/`)

The `.idl` files in `idl/` are the contents of the npm package [`@webref/idl`](https://www.npmjs.com/package/@webref/idl) at the version recorded in `idl/manifest.json`, with the registry's integrity value for the tarball and a SHA-256 for every file. `tools/fetch-idl.sh` re-fetches them. The package is built by the [webref](https://github.com/w3c/webref) project from the specifications' published Web IDL.

- The package and its tooling are licensed under the MIT License, Copyright (c) 2020 World Wide Web Consortium. The licence text is `idl/LICENSE-webref`.
- Each `.idl` file is an extract from a specification, and the specification's own licence applies to the extract. Every file names its source specification in its header. In summary:
  - WHATWG Standards (DOM, HTML, Fetch, URL, Encoding, Streams, Storage, XHR, WebSockets, Console, Notifications, Fullscreen and others) are licensed under the Creative Commons Attribution 4.0 International License; their code snippets, including the IDL, are also available under the BSD 3-Clause License. See https://whatwg.org/licensing.
  - W3C specifications (CSSOM, CSSOM View, UI Events, Pointer Events, IndexedDB, Web Crypto, Web Animations, SVG, Service Workers and others) are published under the W3C Software and Document License or the W3C Document License. See https://www.w3.org/copyright/software-license/ and https://www.w3.org/copyright/document-license/. Code in the specifications, including the IDL, may be used under the W3C Software and Document License.
  - Other extracts (WebGL, WebGPU, WebXR and further Community Group or Working Group drafts) carry the licence stated by their publisher.
- The files are used as data by the generator tool and are not modified.

## Unicode and Encoding Standard data (`src/RecursiveAI.OneWebRuntime/Data/`)

Two binary files are generated from published data by `tools/data/gen-data.py` and embedded in the library. `tools/data/manifest.json` records every source URL, licence and SHA-256, and the SHA-256 of each output; `tools/data/fetch-data.sh` re-fetches the sources and the generator rebuilds the files byte for byte.

- **`unicode-idna.bin`**: tables derived from the Unicode Character Database and the UTS #46 IDNA mapping table (`IdnaMappingTable.txt`, `UnicodeData.txt`, `DerivedNormalizationProps.txt`, `DerivedJoiningType.txt`, `DerivedBidiClass.txt`, `DerivedCombiningClass.txt`), Unicode 18.0.0. Used for URL host processing (domain to ASCII) and normalization.
  - Licence: Unicode License v3. Copyright © 1991-2026 Unicode, Inc. The licence is at https://www.unicode.org/license.txt and applies to the data files and to this derived data; its copyright and permission notice must accompany copies:

    ```text
    Copyright © 1991-2026 Unicode, Inc.

    Permission is hereby granted, free of charge, to any person obtaining a
    copy of data files and any associated documentation (the "Data Files") or
    software and any associated documentation (the "Software") to deal in the
    Data Files or Software without restriction, including without limitation
    the rights to use, copy, modify, merge, publish, distribute, and/or sell
    copies of the Data Files or Software, and to permit persons to whom the
    Data Files or Software are furnished to do so, provided that either (a)
    this copyright and permission notice appear with all copies of the Data
    Files or Software, or (b) this copyright and permission notice appear in
    associated Documentation.

    THE DATA FILES AND SOFTWARE ARE PROVIDED "AS IS", WITHOUT WARRANTY OF ANY
    KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF
    MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT OF
    THIRD PARTY RIGHTS.

    IN NO EVENT SHALL THE COPYRIGHT HOLDER OR HOLDERS INCLUDED IN THIS NOTICE
    BE LIABLE FOR ANY CLAIM, OR ANY SPECIAL INDIRECT OR CONSEQUENTIAL DAMAGES,
    OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
    WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
    ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THE DATA
    FILES OR SOFTWARE.

    Except as contained in this notice, the name of a copyright holder shall
    not be used in advertising or otherwise to promote the sale, use or other
    dealings in these Data Files or Software without prior written
    authorization of the copyright holder.
    ```
- **`encoding-indexes.bin`**: the single-byte and multi-byte index tables of the WHATWG Encoding Standard (`indexes.json`), used by `TextDecoder` for the legacy encodings.
  - Licence: Copyright © WHATWG (Apple, Google, Mozilla, Microsoft). Creative Commons Attribution 4.0 International License (https://creativecommons.org/licenses/by/4.0/); portions of the standard incorporated into source code are licensed under the BSD 3-Clause License instead. See https://encoding.spec.whatwg.org/ and https://whatwg.org/licensing.

## Public Suffix List (`src/RecursiveAI.OneWebRuntime/Data/public-suffix-list.bin`)

The rules of the [Public Suffix List](https://publicsuffix.org/), version `2026-12-18_13-31-53_UTC`, without comments and compressed, embedded in the library. The cookie store uses it to refuse cookies for a whole public suffix and to find a URL's site. `tools/data/refresh-psl.py` rebuilds the file and prints the version and SHA-256 of what it read; the source has SHA-256 `6b5c49ce1c462b04ebeab445561f046fba96546de629df84c0b10765015d278c`.

- Licence: Mozilla Public License 2.0, https://mozilla.org/MPL/2.0/. The source form of the list is at https://publicsuffix.org/list/public_suffix_list.dat.

## Shoelace excerpt (`tests/OneWebRuntime.Generators.Sample/npm/`)

The proxy generator's sample project carries a small excerpt of the published declaration files and custom elements manifest of [`@shoelace-style/shoelace`](https://github.com/shoelace-style/shoelace) 2.20.1 (the `sl-button` element and the files it imports) under `owr-npm/types/@shoelace-style/shoelace@2.20.1/`, unmodified apart from the excerpting. The files are test input only and are not part of any shipped package.

- Licence: MIT. Copyright (c) 2020 A Beautiful Site, LLC (Cory LaViska). The licence text is `LICENSE.md` beside the excerpt.

The sample's `lit` declarations and its `owr-sample-counter` package are written for this repository and carry no third-party text.

## npm packages the JsComponents sample resolves at build time (not vendored)

The sample (`samples/JsComponents`) names these in `<JsPackage>` items; the build step downloads them from the npm registry and embeds them in the sample app only. Neither is part of a shipped library package.

- [`lit`](https://lit.dev) 3.3.3 with `lit-html`, `@lit/reactive-element` and `@lit-labs/ssr-dom-shim`: BSD-3-Clause, Copyright (c) 2017 Google LLC.
- [`@github/tab-container-element`](https://github.com/github/tab-container-element) 4.9.0: MIT, Copyright (c) 2018-2020 GitHub, Inc.

## npm packages the VueApp sample resolves at build time (not vendored)

The sample (`samples/VueApp`) names `vue` 3.5.47 in a `<JsPackage>` item; the build step downloads it and its dependencies (`@vue/runtime-dom`, `@vue/runtime-core`, `@vue/reactivity`, `@vue/shared`, `@vue/compiler-dom`, `@vue/compiler-core`, `@vue/compiler-sfc`, `@vue/server-renderer`) from the npm registry and embeds them in the sample app only. Not part of a shipped library package.

- [`vue`](https://vuejs.org) and the `@vue/*` packages: MIT, Copyright (c) 2018-present, Yuxi (Evan) You and Vue contributors.

## Test tooling fetched at run time (not vendored)

`tools/Oracle/fetch/` downloads these into a local cache for test runs. None is committed, packed or redistributed.

- **Chrome for Testing and chromedriver**, pinned by version and SHA-256 in `fetch-chrome.sh`, run as black boxes (the Chrome licence terms and the third-party notices shipped with the download apply).
- **web-platform-tests**, at the revision pinned in `fetch-wpt.sh`, under the 3-Clause BSD License (`LICENSE.md` in the checkout; Copyright web-platform-tests contributors). Test files run on the engine; none is copied into this repository except the four unmodified harness files in `testdata/wpt-resources/` (testharness.js, testharnessreport.js, testdriver.js, testdriver-actions.js, with their `LICENSE.md`), which the headless host's tests run.
- **Fonts** listed with URLs and SHA-256 in `fonts.tsv`: Liberation 2.1.5 (SIL Open Font License 1.1), Carlito and Caladea (SIL Open Font License 1.1), Noto Sans Symbols 2 (SIL Open Font License 1.1). Used only so Chrome lays text out with the same fonts as our renderer.

## npm packages the router sample runs (`samples/RouterApp.Elements/`)

Not in the repository: the sample's build fetches them from the npm registry at the versions and integrity values in `samples/RouterApp.Elements/onewebruntime.lock.json` and embeds the converted modules in the sample's assembly. They are inputs to the sample and are not part of the library's packages. React, React DOM and the `@types` packages are the ones listed under the React sample.

- **react-router** (8.5.3): MIT License, Copyright (c) React Training LLC 2015-2019, Copyright (c) Remix Software Inc. 2020-2021.
- **@remix-run/route-pattern** (0.22.1): MIT License, Copyright (c) 2025 Shopify Inc.
- **cookie-es** (3.1.1): MIT License, Copyright (c) Pooya Parsa <pooya@pi0.io>.

Each package's licence text is the standard MIT text printed for the React sample below; it ships inside the package the build downloads.

## npm packages the React sample runs (`samples/ReactApp.Elements/`)

These packages are not in the repository: the sample's build fetches them from the npm registry at the versions and integrity values in `samples/ReactApp.Elements/onewebruntime.lock.json` and embeds the converted modules in the sample's assembly. They are inputs to the sample and are not part of the library's packages.

- **react**, **react-dom** (19.3.1) and **scheduler** (0.28.0): MIT License, Copyright (c) Meta Platforms, Inc. and affiliates.
- **@types/react** (19.3.1) and **@types/react-dom** (19.3.0): MIT License, Copyright (c) Microsoft Corporation. The proxy generator reads their declarations at build time.
- **csstype** (3.2.4): MIT License, Copyright (c) 2017-2018 Fredrik Nicol.

```text
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

## npm packages the Solid sample runs (`samples/SolidApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/SolidApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly. They are inputs to the sample and are not part of the library's packages. Each is under the MIT License (the text above), with these notices:

- **solid-js** (2.0.4), **@solidjs/web** (2.0.4) and **@solidjs/html** (2.0.2): Copyright (c) 2016-2025 Ryan Carniato.
- **@solidjs/signals** (2.0.4): Copyright (c) 2023-2025 Ryan Carniato.
- **seroval** (1.8.5) and **seroval-plugins** (1.8.1): Copyright (c) 2025 Alexis Munsayac.
- **csstype** (3.2.4): Copyright (c) 2017-2018 Fredrik Nicol; the proxy generator reads its declarations at build time.

## npm packages the Material Web sample runs (`samples/MaterialApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/MaterialApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly. They are inputs the sample runs, not part of the library.

- **@material/web** (2.5.0): Copyright 2023 Google LLC, Apache License 2.0 (https://www.apache.org/licenses/LICENSE-2.0). Its dependencies **lit**, **@lit/context** and **@lit/reactive-element** are BSD-3-Clause (Copyright Google LLC) and **tslib** is 0BSD (Copyright Microsoft Corporation).
- **@fontsource/roboto** (5.3.0): the Roboto font files, Copyright 2011 The Roboto Project Authors, SIL Open Font License 1.1 (https://openfontlicense.org); the package's own files are MIT.
- The icons in the sample are inline SVG paths written for it.
## npm packages the Svelte sample runs and compiles with (`samples/SvelteApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/SvelteApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly; Svelte's own compiler, one of them, compiles the sample's components during the build. They are inputs to the sample and are not part of the library's packages. All are under the MIT License (the text above) except the two noted:

- **svelte** (5.60.2): Copyright (c) 2016-2025 Svelte contributors.
- **acorn** (8.19.0): Copyright (C) 2012-2022 by various contributors (see the package's AUTHORS).
- **@sveltejs/acorn-typescript** (1.0.13): tyrealhu and the Svelte team.
- **@jridgewell/gen-mapping**, **remapping**, **resolve-uri**, **sourcemap-codec** and **trace-mapping**: Justin Ridgewell.
- **clsx** (2.1.1): Luke Edwards. **esm-env** (1.2.2): Ben McCann. **devalue**, **esrap**, **is-reference**, **locate-character**, **magic-string** and **zimmerframe**: Rich Harris and contributors.
- **aria-query** (5.3.1) and **axobject-query** (4.1.0): Jesse Beach, under the Apache License 2.0 (https://www.apache.org/licenses/LICENSE-2.0). The compiler reads their tables to check accessibility warnings.

## npm packages the Shoelace and Web Awesome sample runs (`samples/ShoelaceApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/ShoelaceApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly. They are inputs to the sample and are not part of the library's packages. Each is under the MIT License (the text is the one in `LICENSE-MIT`, with its own copyright line).

- **@shoelace-style/shoelace** (2.20.1): Copyright (c) 2020 A Beautiful Site, LLC.
- **@awesome.me/webawesome** (3.15.0): Copyright (c) 2025 Fonticons, Inc.
- **Bootstrap Icons**, the icon set Shoelace ships under `dist/assets/icons` (the sample embeds `gear`, `house`, `info-circle` and `check2`, with the set's own `LICENSE`): Copyright (c) 2019-2024 The Bootstrap Authors, MIT License.
- **lit** and its dependencies (see the JsComponents entry above), which both libraries are built on.

## npm packages the d3 sample runs (`samples/D3App.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/D3App.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly. They are inputs to the sample and are not part of the library's packages.

- **d3** (7.9.2) and its `d3-*` modules (`d3-array`, `d3-axis`, `d3-brush`, `d3-chord`, `d3-color`, `d3-contour`, `d3-delaunay`, `d3-dispatch`, `d3-drag`, `d3-dsv`, `d3-ease`, `d3-fetch`, `d3-force`, `d3-format`, `d3-geo`, `d3-hierarchy`, `d3-interpolate`, `d3-path`, `d3-polygon`, `d3-quadtree`, `d3-random`, `d3-scale`, `d3-scale-chromatic`, `d3-selection`, `d3-shape`, `d3-time`, `d3-time-format`, `d3-timer`, `d3-transition`, `d3-zoom`) and **internmap**, **delaunator**: Copyright Mike Bostock (the d3 modules and internmap) and Vladimir Agafonkin (delaunator), under the ISC License:

  > Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby granted, provided that the above copyright notice and this permission notice appear in all copies.
  >
  > THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

- **d3-scale-chromatic** also carries colour scheme data from ColorBrewer (Cynthia Brewer, Apache License 2.0) and other schemes under their own notices, which the package's LICENSE lists.
- **rw** (1.3.3): Copyright Mike Bostock, BSD-3-Clause. **robust-predicates** (3.0.3): Vladimir Agafonkin, the Unlicense (public domain). **commander** (7.2.0): TJ Holowaychuk, MIT. **iconv-lite** (0.6.3): Alexander Shtuchkin, MIT. **safer-buffer** (2.1.2): Nikita Skovoroda, MIT.
- **@types/d3**, the `@types/d3-*` packages and **@types/geojson** (declarations only, read by the proxy generator): MIT License (the text above), Copyright Microsoft Corporation and DefinitelyTyped contributors.

## npm packages the Chart.js sample runs (`samples/ChartApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/ChartApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly; the proxy generator reads their declarations at build time. They are inputs to the sample and are not part of the library's packages. Each is under the MIT License (the text above), with these notices:

- **chart.js** (4.6.2): Copyright (c) 2014-2024 Chart.js Contributors.
- **@kurkle/color** (0.6.6): Copyright (c) 2018-2024 Jukka Kurkela.

## npm packages the CodeMirror sample runs (`samples/EditorApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/EditorApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly; the proxy generator reads their declarations at build time. They are inputs to the sample and are not part of the library. All are MIT-licensed.

- **codemirror** (6.0.2), **@codemirror/state** (6.7.6), **@codemirror/view** (6.44.2), **@codemirror/language** (6.13.1), **@codemirror/commands** (6.11.2), **@codemirror/search** (6.7.3), **@codemirror/autocomplete** (6.20.4), **@codemirror/lint** (6.9.8), **@codemirror/lang-javascript** (6.2.5) and **@codemirror/streamparser** (6.0.0): Copyright (C) 2018-2021 by Marijn Haverbeke <marijn@haverbeke.berlin> and others.
- **@lezer/common** (1.5.7), **@lezer/highlight** (1.2.5), **@lezer/javascript** (1.5.7), **@lezer/lr** (1.4.13) and **style-mod** (4.1.5): Copyright (C) 2018 by Marijn Haverbeke <marijn@haverbeke.berlin> and others.
- **w3c-keyname** (2.2.8): Copyright (C) 2016 by Marijn Haverbeke <marijn@haverbeke.berlin> and others. **crelt** (1.0.7): Copyright (C) 2020 by Marijn Haverbeke. **@marijn/find-cluster-break** (1.0.4): Copyright (C) 2024 by Marijn Haverbeke.
## npm packages the booking-form sample runs (`samples/UtilitiesApp.Elements/`)

Fetched at build time from the npm registry at the versions and integrity values in `samples/UtilitiesApp.Elements/onewebruntime.lock.json`, converted and embedded in the sample's assembly; the proxy generator reads their declarations at build time. They are inputs to the sample and are not part of the library's packages. Each is under the MIT License (the text above), with these notices:

- **date-fns** (4.4.0): Copyright (c) 2021 Sasha Koss and Lesha Koss https://kossnocorp.mit-license.org
- **zod** (4.6.7): Copyright (c) 2025 Colin McDonnell
