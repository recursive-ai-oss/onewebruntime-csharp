# Naming rules: Web IDL to C#

The public C# API is generated from the specifications' Web IDL. The rules below decide every name and type. `tools/IdlGen/Naming.cs` and `tools/IdlGen/TypeMapper.cs` implement them and `tests/IdlGen.Tests` pins each one. The aim is that a web developer finds `document.QuerySelector("x")` without a map: spec names stay recognisable, and only what C# requires or conventionally expects changes.

## Names

| IDL | C# | Rule |
|---|---|---|
| interface, dictionary, enum, callback, namespace name | the same name: `HTMLElement`, `XMLHttpRequest`, `URLSearchParams` | Types keep the spec name verbatim, acronyms included, so a type is found by the name the specifications and MDN use. |
| attribute, operation | first letter upper-cased: `querySelector` → `QuerySelector`, `innerHTML` → `InnerHTML` | Only the first letter changes, so `getElementById` is `GetElementById` and acronyms stay as written. |
| constant | `DOCUMENT_POSITION_PRECEDING` → `DocumentPositionPreceding` | Words split on `_`, each capitalised. |
| enum value | `"no-cors"` → `NoCors`, `"text/html"` → `TextHtml`, `""` → `Empty`, `"2d"` → `_2d`, `"UTF-8"` → `Utf8` | Split on anything that is not a letter or digit, capitalise each word, lower-case an all-capitals word, prefix `_` before a leading digit. Each enum carries a map between members and the spec strings. |
| parameter | the IDL name; a C# keyword gets `@`: `object` → `@object` | |
| escaped IDL identifier `_interface` | `interface` | The underscore only escapes an IDL keyword. |
| spec group namespace | `RecursiveAI.OneWebRuntime.<Group>` | One namespace per spec group (`Dom`, `Html`, `Cssom`, `Events`, `Fetch`, `Url`, `Encoding`, `Streams`, `Storage`, `IndexedDb`, `Svg`, …). IDL files not in the override table get the PascalCase of the file's name. The table lives in `Naming.cs`; each entry puts related files in one group so an unused group trims away as a unit. |

When two members of one type get the same C# name (an enum value pair such as `"nocors"` and `"no-cors"`, an event whose name equals an attribute) the generator appends a suffix and reports it. A member whose name equals its enclosing type's gets an underscore suffix, because C# forbids it.

A few type names (`Range`, `File`, `Text`, `Attr`, `Comment`) are also names of .NET types. They live in their group namespace; code that imports both qualifies or aliases them, as it would for any library that mirrors the web platform's names.

## Types

| IDL | C# |
|---|---|
| `boolean` | `bool` |
| `byte`, `octet` | `sbyte`, `byte` |
| `short`, `unsigned short` | `short`, `ushort` |
| `long`, `unsigned long` | `int`, `uint` |
| `long long`, `unsigned long long` | `long`, `ulong` |
| `float`, `double` (and `unrestricted`) | `float`, `double` |
| `bigint` | `System.Numerics.BigInteger` |
| `DOMString`, `USVString`, `ByteString`, `CSSOMString` | `string` |
| `any` | `object?`: null, `bool`, `double`, `string`, `BigInteger`, platform objects, and the bindings' value type for anything else |
| `object`, `symbol` | `object` |
| `undefined` | `void` (`Task` inside `Promise`) |
| `ArrayBuffer`, `ArrayBufferView`, `BufferSource`, typed arrays | `Memory<T>` of the element type (`Float32Array` → `Memory<float>`; the untyped ones `Memory<byte>`) |
| `WindowProxy` | `Window` |
| `T?` | `T?` |
| `Promise<T>` | `Task<T>`; `Promise<undefined>` → `Task` |
| `sequence<T>`, `FrozenArray<T>` | `IReadOnlyList<T>` |
| `ObservableArray<T>` | `IList<T>` (the live list; script gets one observable array exotic object over it, Web IDL §3.10, whose element writes and removals call the list's own members) |
| `record<K, V>` | `IReadOnlyDictionary<K, V>` |
| `async_sequence<T>` | `IAsyncEnumerable<T>` |
| union `(A or B)` | `RecursiveAI.OneWebRuntime.Union<A, B>`. Typedefs resolve, nested unions flatten, a nullable member makes the union nullable, members that map to the same C# type collapse (`DOMString or USVString` is `string`), and one member left is that type. |
| typedef | resolved to its target; no alias type is emitted |

## Members

- **Attributes** become properties; `readonly` has no setter. Event handler attributes (type `EventHandler`, `OnErrorEventHandler` or `OnBeforeUnloadEventHandler`, name `on…`) become a C# event named by the event type (`onclick` → `Click`, `onreadystatechange` → `ReadyStateChange`; compound names the IDL runs together are listed in `Naming.cs`), beside the standard `AddEventListener`, `RemoveEventListener` and `DispatchEvent` methods. A collision with another member appends `Event`.
- **Operations** become methods with the IDL name; IDL overloads stay overloads. A `Promise` result is a `Task` with no `Async` suffix, so the spec name stays.
- **Special operations**: a `getter` with an integer argument becomes an indexer on `uint`, with a string argument an indexer on `string`; `setter` and `deleter` pair with them; a bare or named `stringifier` becomes `ToString()`.
- **Constructors** become C# constructors; `[LegacyFactoryFunction]` is exposed to script only.
- **Constants** become `public const` members.
- **`iterable`, `maplike`, `setlike`, `async_iterable`** make the type implement `IEnumerable<…>`, `IReadOnlyDictionary`/`IDictionary`, `IReadOnlySet`/`ISet` and `IAsyncEnumerable<…>`, plus the IDL's `keys`, `values`, `entries` and `forEach` under their spec names.
- **Dictionaries** become classes with `init`-only properties; `required` members use the C# `required` modifier; a dictionary's parent is its base class; an optional dictionary argument is nullable and defaults to `null`.
- **Enums** become C# enums with a spec-string map in both directions.
- **Callback functions** become delegates named as the callback; **callback interfaces** become interfaces.
- **Namespaces** become static classes.
- **`[Exposed]`** decides which realm kinds (window, worker, worklet) register the type's binding. The C# type exists wherever its group is referenced.
- **Partial definitions and mixins** merge into the one C# type. The type lives in the group of its primary definition.
- **Behavioural extended attributes** (`[CEReactions]`, `[SameObject]`, `[Replaceable]`, `[PutForwards]`, `[LegacyUnforgeable]`, `[Clamp]`, `[EnforceRange]`) are read by the generator and show in the C# surface only through the types they imply.

## Parsed input

`IdlParser` reads Web IDL's grammar (Web IDL §2): interfaces, mixins, partials, `includes`, namespaces, dictionaries, enums, typedefs, callbacks and callback interfaces, constants, attributes, operations with specials, constructors, `iterable`, `async_iterable`, `maplike` and `setlike`, and extended attributes in each of their forms. `IdlModel` merges the parsed files: partials into their primary definition (in any file order), mixins to their includers, with `[Exposed]` and `[SecureContext]` on a partial carried to its members. Problems (syntax errors with file, line and column, duplicate primary definitions, a partial with no primary, an `includes` of an unknown type) are diagnostics on the model, and the committed snapshot has none.
