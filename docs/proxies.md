# Typed C# proxies for JavaScript packages

`RecursiveAI.OneWebRuntime.Generators` is a Roslyn source generator. It reads a package's TypeScript declarations (`.d.ts`) and its custom elements manifest (`custom-elements.json`, the Custom Elements Manifest format) and emits typed C# over the same object model the web API uses, so a JavaScript component is used from C# like a C# one. This page is the shape of the output and the input it accepts.

## Input

The generator reads `AdditionalFiles` with these metadata (the `.Build` step sets them for each `JsPackage`):

| Metadata | Meaning |
|---|---|
| `OwbKind` | `Types` for a `.d.ts`, `Elements` for a `custom-elements.json`. |
| `OwbPackage` | The npm package name. |
| `OwbVersion` | The resolved version. |
| `OwbNamespace` | The C# namespace to emit into; default `<RootNamespace>.JsPackages.<PackageName in PascalCase>`. |

Accepted `.d.ts` subset: `export` of classes, interfaces, functions, `const`s, enums, type aliases and namespaces; generics with constraints; unions, intersections of object types, literal types, tuples, arrays, `Promise<T>`, `Record<K, V>`, `Partial`, `Readonly`, optional and readonly members, overloads, `this` types and `extends`/`implements`. Unsupported constructs (mapped and conditional types beyond the common utilities, `infer`, template literal types in positions that need a value) map to `object?` with the original text in an XML comment and a warning, never an error.

## Output

### Custom elements become typed `Element` subclasses

For each element in the manifest's `declarations` with `customElement: true` and a `tagName`:

- A class named from the manifest's class name, deriving from the generated base for its superclass (`LitElement`, `HTMLElement`, or another element in the manifest).
- **Properties** (`members` of kind `field` with `privacy` public, plus attributes with a corresponding field) become C# properties with the mapped type. A property reflected to an attribute is read and written through the property; a read-only or `static` member keeps that shape.
- **Methods** become methods; a method returning a promise returns `Task<T>`.
- **Events** become C# events named by the event (`sl-change` → `SlChange`), with the manifest's event type when it names one, else `CustomEvent`.
- **Slots** become `SetSlot`/`GetSlot` accessors keyed by the slot name; a named slot offers typed content methods, the default slot offers `Children`.
- **CSS parts and custom properties** become string constants on a nested `Parts` and `Styles` class.
- A static `TagName` constant and a `Define()` method that loads the element's module and registers the tag with the realm's custom element registry (`customElements.define`) if the package does not do so on import.
- Instances are created by `document.CreateElement` or by markup; the proxy type is chosen by tag name, so `document.QuerySelector<ShoelaceButton>("sl-button")` returns the typed object, and it is the same C# instance the wrapper cache returns for that element.

### Plain modules become typed facades

For a module without custom elements, a static class named after the module holds one member per export:

- functions become static methods; overloads stay overloads; generics keep their type parameters when they can be expressed, else the parameter becomes `object?`;
- classes become C# classes whose constructors and methods call into the script class;
- `const` values become static properties read on first use;
- type aliases of unions become `Union<…>`; literal unions of strings become enums with a spec-string map, as for Web IDL enums.

Every call goes through the realm: arguments are converted by the same marshalling the web API bindings use, errors name the C# member and the argument path, and a script exception arrives as an exception that keeps the script stack.

## Diagnostics

Ids are `OWR` plus four digits. Each says what was skipped or changed and why: unsupported declaration construct (warning, member falls back to `object?`); name collision resolved by suffix (warning); a manifest class without a tag name; a manifest that fails to parse (error, with line and column); a declaration file larger than the bound (error).

Inputs are parsed in bounded, safe C#: file size, nesting depth and member counts have limits, and a hostile or malformed file is a diagnostic, never a crash or a corrupt output.
