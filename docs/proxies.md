# Typed C# proxies for JavaScript packages

`RecursiveAI.OneWebRuntime.Generators` is a Roslyn source generator. It reads the TypeScript declarations (`.d.ts`) and the custom elements manifest (`custom-elements.json`, the Custom Elements Manifest format) of the npm packages a project asks for, and writes typed C# over the same object model the web API uses, so a JavaScript component or library is used from C# like a C# one. This page is the input it accepts, the shape of the output, the type mapping and the diagnostics.

## Using it

```xml
<ItemGroup>
  <PackageReference Include="RecursiveAI.OneWebRuntime" />
  <PackageReference Include="RecursiveAI.OneWebRuntime.Build" />
  <PackageReference Include="RecursiveAI.OneWebRuntime.Generators" />
  <JsPackage Include="@shoelace-style/shoelace" Version="2.20.1" />
  <JsPackage Include="date-fns" Version="4.4.0" ProxyNamespace="App.Dates" />
</ItemGroup>
```

Every `JsPackage` that the build step resolves as a root gets one generated file, `OneWebRuntime.Proxies.<package>.g.cs`. The packages it depends on are read for their types but get no file of their own. Optional metadata on a `JsPackage` item:

| Metadata | Meaning | Default |
|---|---|---|
| `ProxyNamespace` | The C# namespace to emit into. | `<RootNamespace>.<PackageName in PascalCase>` (`@shoelace-style/shoelace` → `Shoelace`, `date-fns` → `DateFns`, `chart.js` → `ChartJs`) |
| `ProxyFacade` | The name of the static class that holds the package's functions and values. | The PascalCase package name |
| `ProxyEntries` | The module specifiers to expose, separated by commas (`pkg,pkg/extras`). | The package name |
| `ProxyGenerate` | `false` resolves and embeds the package, and lets others read its types, but writes no proxies for it. | `true` |

`<JsGenerateProxies>false</JsGenerateProxies>` turns the step off for a project.

A package that is not resolved from npm (the app's own module) is declared with `JsPackageDeclaration` and `JsPackageIndex` items and takes the same metadata on a `JsPackageOptions` item:

```xml
<JsPackageDeclaration Include="js/owr/types/**/*.d.ts" />
<JsPackageIndex Include="js/owr/packages.json" />
<JsPackageOptions Include="my-app" ProxyNamespace="MyApp.React" ProxyFacade="AppModule" />
```

Every index (the build's and your own) contributes to one module tree, so your package's declarations can import the npm packages. **Packages that generate into one namespace share their types**: the first package (in name order) to write a type owns it and the others refer to it, so a `FunctionComponent<P>` from your module passes to `React.createElement` from react's proxies. Give two packages one namespace only when types of one name mean the same thing in both.

## Input

The generator package's `build/` files turn the npm build step's items (`docs/npm-build.md`) into `AdditionalFiles`, tagged with `OwrKind`:

| `OwrKind` | Source item | File |
|---|---|---|
| `Index` | `JsPackageIndex` | `packages.json`: every resolved package with its name, version, root flag, directory and `customElements` path |
| `Declaration` | `JsPackageDeclaration` | every `.d.ts`, `.d.mts` and `.d.cts` under `owr-npm/types/<name>@<version>/` |
| `Manifest` | `JsPackageManifest` | every `custom-elements.json` there |
| `PackageJson` | `owr-npm/types/**/package.json` | the `package.json` of each package (module resolution reads `exports`, `types`, `main`) |
| `Options` | written from the `Proxy*` metadata | `owr-npm/proxy-options.tsv`, one tab-separated line per package: name, namespace, facade, entries, generate |

The generator mounts each package at a virtual `node_modules/<name>/` and resolves imports the way the TypeScript handbook describes for Node-style packages: relative paths with `.js`/`.ts` extension substitution, `package.json` `exports` with the `types` condition first, then `types`/`typings`, `main`, an index file, and the `@types/<name>` fallback. Of two versions of one package the root, then the highest version, is the one other packages' imports find. A file without `OwrKind` is ignored. `typesVersions` is not read.

Inputs are parsed in bounded, safe C#. A hostile or malformed file is a diagnostic, never a crash or a corrupt output:

| Bound | Value |
|---|---|
| Declaration nesting depth | 256 |
| JSON nesting depth and size (`custom-elements.json`, `package.json`, `packages.json`) | 128 levels, 64 MiB |
| Files read for one package graph | 20,000 |
| Types emitted per package | 4,000 (the rest become `JsValue` and are counted) |

## Output

Output is deterministic: types sort by name, members keep declaration order.

### Custom elements become typed `Element` subclasses

For each element of the manifest with a tag name (and, for a package without a manifest, each entry of `HTMLElementTagNameMap` that its declarations add):

- A partial class named from the declaration's class name, deriving from the generated base for its superclass (`LitElement`, another element of the package) or from `RecursiveAI.OneWebRuntime.Html.HTMLElement`. It carries `[JsElement("tag-name", Module = "…")]` and a `Tag` constant.
- **Properties** (public fields and accessors of the declaration, merged with the manifest's `fields`) become C# properties with the mapped type, read and written on the live element. A read-only member has no setter. A member whose name is already a member of the platform element chain (`Title`, `Dir`, `Focus`, …) is declared with `new`; the list comes from the compilation's `HTMLElement` when it exists and from a table built from the Web IDL otherwise.
- **Methods** become methods; a method returning a promise returns `Task` or `Task<T>`. Lifecycle methods (`render`, `updated`, `connectedCallback`, …) and `private`, `protected`, `#` and `_`-prefixed members are left out.
- **Events** become C# events named from the event (`sl-change` → `SlChange`) with `EventHandler<CustomEvent<TDetail>>` when the manifest or declaration types the detail, and the platform `Event` or its named subclass otherwise.
- **Slots, CSS parts and CSS custom properties** become string constants on nested `Slots`, `Parts` and `CssProperties` classes (the default slot is `Default`).
- An element the manifest lists without a declaration class is built from the manifest alone (`OWR008`).
- Instances are created by `document.CreateElement` or by markup; the proxy type is chosen by tag name, so the typed object and the element are the same C# instance. Proxies derive from the platform element and do not hold a `JsHandle`.

### Classes and interfaces become typed proxies and records

- A class or interface with behaviour (methods, constructors, statics) becomes a partial class deriving from `JsProxy`, holding a `JsHandle`, with `IJsProxyFactory<T>.Wrap`. Its constructor calls `new` on the script class; static members call the class's static side. `extends`/`implements` become the C# base class when it is a proxy and are flattened otherwise.
- An interface or inline object type that only has data members becomes a `JsRecord` subclass: properties kept in a dictionary and passed as a plain object, so an optional property the caller never set is absent, not `undefined`.
- Generics keep their type parameters (a parameter named like a member gets an `Arg` suffix, `OWR005`); `this` types become the declaring type.
- Index signatures become a C# indexer; call signatures become an `Invoke` method.

### Modules become static facades

A static partial class per package (named by `ProxyFacade`) holds one member per export: functions become static methods (overloads stay overloads), `const` values become static properties read on use, namespaces become nested static classes, `export default` keeps its name. A function and a namespace of one name merge, with the namespace renamed `<Name>Members` on a clash.

A constant whose type is a function (`declare const createApp: CreateAppFunction<Element>` with `type CreateAppFunction<H> = (root: Component, props?: Data | null) => App<H>`, a function type literal, or an interface with only call signatures) is a function of the module: one static method of the facade per signature, named after the export, with the alias's type arguments bound. A script function cannot be read back as a delegate, so a delegate-typed property would fail on first use.

`JsRecord.ToProperties()` returns the properties set in C# as the dictionary of script values a `Record<string, unknown>` parameter maps to, so a typed options class can be passed where a call takes a bag of properties.

### Runtime surface

The generated code calls only these types, in `RecursiveAI.OneWebRuntime.Proxies` (package `RecursiveAI.OneWebRuntime`) plus `RecursiveAI.OneWebRuntime.Union<…>`, `RecursiveAI.OneEcma.JsValue`, and the generated platform types it names:

| Type | Role |
|---|---|
| `JsHandle` | A realm and a script value; equal when both are. |
| `JsProxy`, `IJsProxyFactory<T>` | Base of class proxies and the AOT-safe `Wrap` factory. |
| `JsRecord`, `IJsRecord` | Base of option-bag classes; `IJsRecord.Properties` is what the host spreads into a call. |
| `JsRest` | Marks a C# `params` array as a script rest parameter. |
| `CustomEvent<TDetail>` | The typed event argument of an element event. |
| `JsElementAttribute` | Tag name and defining module of an element proxy. |
| `JsBridge` | The static entry the generated members call: property get/set, static and export access, indexers, method and function calls with `Task` variants, `Construct`, `AddListener`/`RemoveListener`. |
| `JsProxyHost` | What a realm implements behind `JsBridge` (set once as `JsBridge.Host`): marshalling, script exceptions with their stack, promise ↔ `Task`, `Convert<T>` of a script result. |

Every call goes through the realm, so arguments convert by the rules of the web API bindings and errors name the C# member and the argument path. The realm-side implementation of `JsProxyHost` belongs with the script host; the generator and these types do not depend on it.

## Type mapping

| TypeScript | C# |
|---|---|
| `string`, `number`, `boolean`, `bigint` | `string`, `double`, `bool`, `BigInteger` |
| `T[]`, `ReadonlyArray<T>`, tuples up to 7, `Iterable<T>` | `IReadOnlyList<T>`, a value tuple, `IEnumerable<T>` |
| `Set<T>`, `Map<K,V>`, `Record<K,V>`, `{ [k: string]: V }` | `IReadOnlySet<T>`, `IReadOnlyDictionary<K,V>` (keys `string` or `double`) |
| `Promise<T>`, `PromiseLike<T>`, `Awaited<T>` | `Task<T>` (`Task` for `void`), the awaited type |
| `Date`, `Error`, typed arrays, `ArrayBuffer`, `BufferSource` | `DateTimeOffset`, `Exception`, `Memory<T>`; a `Date` converts to and from `DateTimeOffset` and `DateTime` as an instant (`docs/utilities.md`) |
| function types and callbacks (up to 16 parameters) | `Func<…>` / `Action<…>` |
| `T \| undefined`, `T \| null`, optional members | `T?` (nullable) |
| union of string literals | an enum with a spec-string map (`<Name>Js.ToJs` / `FromJs`) at the top of a member; `string` nested deeper |
| union of other types | `Union<T1, …, T8>`; more than eight distinct members is `JsValue` |
| `true \| false`, number literals | `bool`, `double` |
| `A & B & { c: T }` of interfaces, classes, aliases of object types and inline object types | one `JsRecord` with every part's members; a part that is a primitive, a type parameter, unresolved, mapped or conditional makes it `JsValue` |
| a conditional type that is one part of an intersection | the members of every branch, optional unless every branch has the member and none marks it optional (Svelte's `MountOptions`) |
| a constructor type in a union with other members | left out of the C# signature (a legacy class-component type beside its function form) |
| `any` as the type argument of a generic class in a parameter | a type parameter of the method |
| `Record<string, any>` as a parameter | the typed record, or a script object (`JsValue`) |
| `Partial`, `Required`, `Readonly`, `Pick`, `Omit`, `ThisType`, `Exclude` | the first argument (`Pick` and `Omit` keep the whole shape, a superset) |
| `NonNullable<T>`, `Extract<T,U>`, `ReturnType<F>` (of a function type or `typeof fn`), `TemplateStringsArray` | `T` without `?`, `U` when it maps (else `T`), the function's return type, `IReadOnlyList<string>` |
| `T extends U ? X : Y` | `X` when `Y` is `never` (and the reverse); one type when both branches map equal; `Union<X, Y>` when both map; else `JsValue` |
| `{ [K in keyof T]: … }` | `T`; `{ [K in "a" \| "b"]: V }` and `{ [K in string]: V }` become dictionaries |
| `T[number]`, `T["name"]` | the element or member type when `T` is an array or a resolvable declaration |
| `any`, `unknown`, `object`, `symbol`, `never`, `infer`, unresolved names, `typeof` of a class | `JsValue` (`RecursiveAI.OneEcma.JsValue`, the dynamic escape hatch), counted and named in `OWR003` |
| platform types (`HTMLElement`, `Event`, `AbortSignal`, …) | the generated web API type of that name |

`Stats` of a run (types, members, typed, with `JsValue`, skipped, elements) are reported by `OWR010`.

## Packages in one namespace

Packages that generate into one namespace share the types they have in common. A declaration keeps one C# name across them: the name the first package gave it, found by its enclosing namespaces and its name as written (`_ZodType` and `ZodType` are two declarations that both read `ZodType`, so the second gets `ZodType2` in every package). A name another package gave to a different declaration is never reused, and a type is written once, by the first package that reaches it. Types with no declaration of their own (an inline object type, a string union) are shared by name.

## Types computed from a type parameter

A library may choose a type by a type parameter: Chart.js's `ChartOptions<TType>` includes `ChartTypeRegistry[TType]['chartOptions']`, and `ChartDataset<TType>` is `DeepPartial<{ [key in ChartType]: { type: key } & ChartTypeRegistry[key]['datasetOptions'] }[TType]> & ChartDatasetProperties<TType, TData>`. A C# class cannot pick its members by a type argument, so the generator writes one record with the members of **every** alternative, all optional: what a caller may set for some value of the parameter. The rules, each in `ProxyMapper.Alternatives.cs`:

- An indexed access `Registry[K]` whose index is not one string literal stands for the type of every property of the interface `Registry` (with its base interfaces); `{ [k in K]: V }[X]` stands for `V`; a literal index into alternatives picks that member of each.
- An intersection part of that kind, or an alias of one, adds the members of every alternative. A part whose alternatives cannot be read (a mapped type whose property names are the keys) is left out and the rest stays typed (`intersection part left out`, OWR003).
- An alternative must be object-like (an interface, an intersection of them, `unknown` for none); one that is a primitive or a tuple leaves the whole access `JsValue`.
- `DeepPartial<T>`, `DeepReadonly<T>` and `DeepRequired<T>` (one type parameter, a conditional type as the body) only change optionality, so they map to their argument; `Omit`, `Pick`, `Partial`, `Required` and `Readonly` keep the full shape of their first argument.
- An interface that extends `{ [P in keyof T]: V }` has the members of `T`, each typed as `V` with `T[P]` replaced by the member's type (Chart.js's `ScriptableAndArrayOptions`, `ScriptableOptions`).
- A union that contains a union is spelled out as one: C# does not chain the implicit conversions of nested `Union<…>`, so `BackgroundColor = "#16a34a"` needs the flat form.
- A method of a record (an options object that script reads and calls: `onClick(event, elements, chart): void`) is a delegate property the caller sets; a record has no script object whose method C# could call.

The record is named for its owner and member and ends in `Options` (`ChartOptions<TType>`, `ChartDatasetOptions<TData, TType>`). Type parameters that only select an alternative are not parameters of the record.

## Classes reached through imports, abstract classes and callbacks

- A class that a package only reaches through an import (a signature of `@codemirror/view` names `EditorState` from `@codemirror/state`) is exported by the package that declares it, not by the one being mapped. The mapper finds the name that package's entry module exports it under, so the class's constructor and statics call `Construct("<package>", "<export>", …)` and `InvokeStatic("<package>", "<export>", …)` on the right module.
- An abstract class (`abstract class Text`) is emitted as an ordinary proxy class. It has no constructor (script cannot `new` it), but script returns instances of its subclasses, and a proxy that could not be made would make every such result fail to convert.
- A class named alone in a callback's parameters (`(update: ViewUpdate) => void`) is registered with the delegate's conversions, so the argument script passes converts. A bare name that is a type parameter of the enclosing class or method (`Facet<Input>`) is never taken for a class of that name.
- A C# delegate passed where a generic parameter stands (`Facet<Input>.of(value)` with `Input` an `Action<ViewUpdate>`) is wrapped as a callback when its closed type was registered by a member that names it (the facet's own accessor does); one that was not stays an error that says so.
- Extensions of CodeMirror's kind (`type Extension = { extension: Extension } | readonly Extension[]`, a recursive alias) are opaque script values (`JsValue`).

## Diagnostics

Each diagnostic says what was skipped or changed and why. The generator never fails the build on an input it does not understand.

| Id | Severity | Meaning |
|---|---|---|
| `OWR001` | warning | Declaration syntax the parser does not understand; names the file and line. The rest of the file still generates. |
| `OWR002` | info | An import that does not resolve to a declaration file. |
| `OWR003` | info | A type that mapped to `JsValue`, with the reason and the number of uses. |
| `OWR004` | info | A declaration or member left out, with the reason (computed or symbol-keyed names, unresolvable exports, type limit). |
| `OWR005` | info | A name collision resolved by a suffix (`…Members`, `…Arg`). |
| `OWR006` | warning | `custom-elements.json` could not be read; the elements come from the declarations alone. |
| `OWR007` | warning | An entry point (`ProxyEntries`) has no declaration file. |
| `OWR008` | info | An element built from the manifest alone, with no declaration class. |
| `OWR009` | warning | The input is invalid: no package index, an index that is not valid JSON, or a package entry without a name or directory. |
| `OWR010` | info | The summary per package: types, members (typed, with `JsValue`), skipped, elements. |

## Limits worth knowing

- `Attributes & P` (an intersection of object types with one type parameter) is `P`; other intersections with a type parameter are `JsValue`.
- A type alias that contains itself (`ReactNode`), or that is a union with an interface extending `Array` of the alias (JSX's `Element` and `ArrayElement`), is `JsValue` as a whole.
- An indexed access `X[keyof X]` over an interface with no members is `never` (dropped from a union).
- A declaration file's namespace or module exports every declaration unless it holds an export declaration or assignment, as in TypeScript: `export function a(); function b();` exports both.

- `typesVersions` is not read.
- The mapper does no type evaluation: a type that depends on the type arguments at the call (`z.infer<typeof schema>`, `T["_zod"]["output"]`) is `JsValue`.
- Members that differ only in the nullability of a reference-type parameter are one C# signature; the generator treats them as such when it decides whether a member hides an inherited one.

## Delegates, module exports and results

- **Delegates to script.** A `Func`/`Action` argument (up to eight parameters) or record property is wrapped by the generated code with `ProxyCallback.From`, which fixes the parameter types at compile time: script gets a function, and calling it converts the arguments with the proxy converters and runs the delegate on the event-loop thread. A delegate inside a union is not wrapped yet.
- **Module-level members** (`ReactDomExports.CreateRoot`, an export of the app's module, constructors and statics) call into the module's namespace. The specifier resolves through the page's import map. A module the page has not loaded is loaded on first use: from C# code outside script and outside a task the call runs the event loop until the module has evaluated; from inside script or a task it throws `InvalidOperationException` naming the module. The namespace is cached per host. These calls use the one installed script host (`JsBridge.Host`), so one realm per process at a time.
- **Lists and dictionaries.** `IReadOnlyList<T>` converts from a script array for the item types the host knows (`string`, `double`, `bool`, `JsValue`, `Element`, `HTMLElement`, `Node`) and, once the generated code has called `JsConversions.List<T>()`, for any item type: a generated record or proxy class, a union, a tuple, another list. `IReadOnlyDictionary<string, T>` converts from a script object the same way (`JsConversions.Dictionary<T>()`; each own enumerable property); a `Dictionary<string, T>` passed to script becomes a plain object. A delegate that script calls registers the lists, dictionaries and classes of its parameters when it is handed over (a property setter or a method argument), as a result does when it is read.
- **Delegates and tuples as results.** A script function that comes back as a result (`createSignal`'s getter, the function `render` returns) converts to the `Func`/`Action` of the declared type, up to eight parameters; calling it calls the function with the arguments converted as for any proxy call. A script array converts to a value tuple of two to seven elements. Before it converts such a result the generated member calls `JsConversions.Func<…>()`, `Action<…>()` or `Tuple<…>()` (and `Class<T>()` for the package's own generic classes inside them): one closed generic method per shape, so there is no reflection and nothing a trimmer or NativeAOT would remove. A delegate inside a union is not converted yet.
- **Results that are generated classes** (proxies and records, generic ones included) register themselves before the result is converted (`IJsRegistered`), so no reflection is needed to make `FunctionComponentElement<P>` for a `P` the runtime has not seen. A class that appears only inside a list, a task or a union is converted only if its package registered it at startup (non-generic records are).
- **Script values.** A member typed as a script value (`ReactNode`, `any`) takes a proxy or record directly: `JsProxy` and `JsRecord` convert implicitly to `JsValue`.

## Registration and metadata at run time

The generator also writes, per package, a module initializer that registers its element classes by tag (`JsElementRegistry`), its record classes and its event argument types, so an element created from markup, `createElement` or `innerHTML` is already the typed class. `JsName`, `JsSlot` and `IJsTextProperties` are described in `embedding.md`. The initializer uses `#pragma warning disable CA2255` (module initializers in a library are what the rule warns about; here the registration must run before the first element is created).
