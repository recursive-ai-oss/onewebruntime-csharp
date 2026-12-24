# The generated C# surface and how behaviour plugs into it

`tools/IdlGen` turns the IDL snapshot in `idl/` into the public C# types of the web platform. Behaviour is hand-written C# in partial classes beside the generated files; nothing about the surface is written by hand. Names and types follow [naming.md](naming.md).

## Running it

```
dotnet run --project tools/IdlGen -- surface            # regenerate src/RecursiveAI.OneWebRuntime/Generated
dotnet run --project tools/IdlGen -- surface --check    # fail when the committed files differ (drift check)
dotnet run --project tools/IdlGen -- implemented src/RecursiveAI.OneWebRuntime   # list the members the generator sees as implemented
```

The output is checked in, deterministic and sorted. Run `surface` after every change to hand-written partial members (see below) and commit the result with it.

- **Which IDL files are generated:** `idl/app-tier.txt`, one file name per line. A group is opted in by adding its file; each file's namespace comes from the table in `Naming.cs`. Members that mention a type from a file that is not listed are left out and recorded in `Generated/dropped.txt`; they appear by themselves when that file is added. `Generated/COVERAGE.md` counts what was emitted per namespace.
- **Layout:** `src/RecursiveAI.OneWebRuntime/Generated/<Group>/<Type>.g.cs`, one file per type (enums, callbacks and dictionaries too). Hand-written files live outside `Generated/`, conventionally `src/RecursiveAI.OneWebRuntime/<Group>/<Type>.cs`.

## What the generator emits for an interface

`public partial class X : <parent interface, or PlatformObject>`, with:

| IDL | Generated | Who writes the behaviour |
|---|---|---|
| attribute | `public virtual partial T Name { get; set; }` | you, as the implementing declaration |
| operation | `public virtual partial R Name(params)` with every parameter required | you |
| `static` member | `public static partial ...` | you |
| operation with trailing `optional` or variadic arguments | extra non-virtual overloads that leave them out and forward the IDL defaults to the full method | nobody |
| constant | `public const` | nobody |
| `constructor(...)` | `public X(params) : this() { Construct(params); }` and `private partial void Construct(params)`; shorter overloads for optional arguments | you write `Construct` |
| no constructor in the IDL | only `protected X()` | you add your own constructors to the partial class |
| anonymous `getter`/`setter` | `public virtual partial T this[uint index]` or `this[string name]` | you |
| named `getter`/`setter` (`item`, `getItem`) | the named method as above, plus a non-virtual indexer that calls it | you write the named method |
| `stringifier` | `public override partial string ToString()`; for a stringifier attribute, a generated `ToString()` over the property | you / nobody |
| `iterable<V>` / `iterable<K,V>` | the type implements `IEnumerable<V>` / `IEnumerable<KeyValuePair<K,V>>`; `partial GetEnumerator()`; generated `Keys()`, `Values()`, `Entries()`, `ForEach(...)` | you write `GetEnumerator` |
| `async_iterable` | `IAsyncEnumerable<...>`; `partial GetAsyncEnumerator(CancellationToken)` | you |
| `maplike` / `setlike` | `Size`, `Has`, `Get`, `Entries()` or `Values()`, and (when not read-only) `Set`/`Add`, `Delete`, `Clear` as partial members; the rest generated | you |
| event handler attribute `onclick` (type `EventHandler`) | `public event System.Action<Event>? Click`, implemented by the generator over `AddEventListener`/`RemoveEventListener` (`Dom.EventHandlerAdapter`) | nobody |

The other two handler types (`onerror` with `OnErrorEventHandler`, `onbeforeunload`) have other signatures and have no C# event yet; they are listed in `dropped.txt`.

A callback interface becomes a C# `interface`, a callback function a `delegate`, a dictionary an `init`-only class (members with a default get it as initializer; a member with no default, or a default C# cannot express, is nullable; `required` members use `required`), an enumeration a C# `enum` plus `<Name>Extensions.ToIdlString()` and `TryParse()`. A namespace becomes a `static partial class`.

## Implementing a member

1. Open (or create) the hand-written partial class: `public partial class Node` in `Dom/Node.cs`.
2. Copy the member's declaration from the generated file and give it a body. The declaration must match the generated one in name, accessibility and modifiers (`public virtual partial`) and in parameter types and return type; parameter names and default values may differ.
   ```csharp
   public partial class Node
   {
       public virtual partial Node? ParentNode => _parent;
       public virtual partial Node? InsertBefore(Node node, Node? child) { ... }
   }
   ```
3. Run `surface`. The generator finds the implementing declaration and stops emitting the not-implemented body for that member. Building without step 3 fails with a duplicate-implementation error, and a mistyped declaration fails with "no defining declaration", so a mismatch is never silent.

Members are `virtual`: a subclass overrides one normally (`public override string NodeName => "#text";`), and the base member may stay unimplemented. Anything that is not a generated member (fields, helpers, internal API, extra constructors) is ordinary C# in the same partial class.

**Not yet implemented.** In C#, a member nobody implemented throws `PlatformMemberNotImplementedException` naming it (`Node.NodeName is not implemented.`). Script does not get it at all: the attribute, operation or constructor is not defined, so `'navigation' in window` is false and a page's own feature test takes its fallback path. An interface whose declared members all lack behaviour, and that nothing creates or derives from, has no interface object either. A member counts as implemented when any class deriving from the declaring one overrides it, and an operation stays when any of its overloads is implemented. `Generated/binding-omitted.txt` lists what is left out. Nothing returns a made-up value.

**Constructors.** Every generated class has a `protected X()` that chains to its parent's, so a hand-written constructor chains with `: this()` and never names the parent. A class whose interface has a public parameterless constructor (`EventTarget`, `Text`, `DOMException`) has `protected X(InheritanceToken token)` instead, because the two would have the same signature; chain to it with `: this(default(InheritanceToken))`. For an IDL constructor, implement `private partial void Construct(...)`: it runs the interface's own constructor steps after the object exists; it does not call the parent interface's `Construct`, so do that explicitly where the spec's steps say so.

**Indexers.** When a class also has a member named `Item` (IDL `item()`), the generated indexers carry `[IndexerName("Indexer")]` and a hand-written partial indexer must repeat it.

**Nullability and defaults.** An `optional` argument with no default is nullable (`int?`); one with a default is the plain type and the default is forwarded by the shorter overload; a dictionary default `{}` is `null`.

## Rules the generator applies

- A member whose C# name equals an inherited member of another kind gets a `_` suffix; one that repeats an inherited member exactly is skipped; a member named like its type gets `_`.
- An event that would collide with a method or an attribute of the same name (`onselect` and `select()`, `onerror` and `error`) gets `Event` appended: `SelectEvent`, `ErrorEvent`. (Known gap: an event handler emitted before an attribute of the same name still hides that attribute.)
- A union with more than eight members is `object`; a union with `undefined` is nullable.
- A callback whose types are outside the generated files is not emitted (and members that use it are dropped).
- `DOMException` is a platform object like any other (`PlatformObject`), not a .NET `Exception`; the bindings turn OneHtml's DOM exceptions into it when they cross into script.
- Members and types are `virtual` and `partial` only where behaviour is needed; nothing is `sealed`.

The generated files carry `#nullable enable` and an auto-generated header, so analyzers skip them; the hand-written side is analysed normally. The project suppresses CA1716 because the spec's `Event` type would otherwise have to be renamed.

The script bindings (interface objects, conversions, brand checks, registration per spec group) are generated by the same tool from the same IDL and are not part of this contract: they call the public members above, so implementing a member makes it work from script too.

## The script side

For every interface the generator also emits `<Name>Js` (in `Generated/<Group>/<Name>.js.g.cs`): its brand, its `InterfaceBinding` and an installer that defines the interface on the engine's platform-object layer (interface object, prototype, attributes, operations, constants, constructors, indexed and named property handlers, iterators). Dictionaries, callback functions and callback interfaces get `FromJs` converters; unions get `JsUnions`; each group gets `<Group>Bindings.Group`, a `BindingGroup` to register with a `BindingRegistry`. Nothing is reflected: a group nobody references is trimmed.

- Conversions follow Web IDL 3.2 (`Bindings/Conv.cs`); a bad argument throws the TypeError Web IDL specifies, and its message names the C# member, the argument path and the types: `EventTarget.AddEventListener: argument 'options.signal' must be an AbortSignal object, got ...`.
- Overloads are resolved by argument count and then by the runtime type of the distinguishing argument (`Bindings/Overload.cs`).
- Exceptions from behaviour: `DomException` becomes the script `DOMException` (name, legacy code, `instanceof DOMException`); `ArgumentException` becomes `TypeError`; anything else keeps its .NET type and stack. A promise-returning member rejects instead of throwing.
- `[CEReactions]` members run between `ICustomElementReactions.Enter()` and `Leave()` of `WebRealm.Reactions`.
- **Context for members that take no realm.** Statics and constructors such as `AbortSignal.timeout`, `AbortSignal.any`, `new AbortController()` and `new Event(...)` get their settings object from the host: when script calls them, `WebRealm.EnterCall` runs around the call and the host sets its ambient value there (the DOM behaviour reads `DomHost.Current`); from C# with no realm the same code reads the ambient value the host set itself.
- Trusted Types unions (`(TrustedHTML or DOMString)` and the like) are the C# type `string`: Trusted Types enforcement is not part of the app tier.
- Not generated (`BindingGaps`, see `Generated/binding-gaps.txt`): a value iterable without an indexed getter. Everything else the app-tier IDL declares has a script side.
- **Constructors and factory functions** (`[Constructor]`, `[LegacyFactoryFunction]`) run through `Binder.Construct`, which opens the host's ambient scope and maps exceptions like every other member, so `new Text()`, `new Range()` and `new Option()` find the running document without a thread-wide fallback. C# callers outside a realm still use `ScriptingContext.MakeCurrent()` (`DomHost.ForConstructor`).
- **Union members that are left out.** Trusted Types members and `MediaSource` are skipped in a union (`TypeMapper.IsSkippedUnionMember`), so `URL.createObjectURL(Blob)` is generated and takes the `Blob`.

## Custom element reactions on the C# surface

A member whose IDL carries `[CEReactions]` (an operation, or an attribute's setter) runs inside the custom element reactions bracket (HTML 4.13.6) for C# callers exactly as for script callers, so a C# call and a script call react in the same order. The generated public member is not virtual: it opens the bracket, calls the behaviour and closes it in a `finally`. The behaviour is a protected virtual partial member named with a `Core` suffix beside it (`SetAttribute` calls `SetAttributeCore`; an attribute `innerHTML` has `InnerHTMLCore`), and the hand-written part implements and overrides that one:

```csharp
public partial class Element
{
    protected virtual partial void SetAttributeCore(string qualifiedName, string value) { ... }
}
```

The bracket asks the object for its custom element machinery (`PlatformObject.ReactionHost`; a node asks its document, a token list or attribute map its element, the registry its own host). An object without one, or a document whose registry was never created, pays one virtual call and a null check. The script bindings call the public member and add no bracket of their own.

## Name collisions of event handlers

An event handler attribute (`onseeking`) becomes the C# event `Seeking`. When an attribute or method of the same type, of an inherited type or of any derived type has that plain name, the attribute or method keeps it and the event gets the suffix `Event` (`SeekingEvent`), whatever order the members are emitted in. The derived types are searched too, because a handler declared once for every element (GlobalEventHandlers) must not hide a later attribute such as `HTMLMediaElement.seeking`.

## Buffer sources

Buffer sources are read and written through the script engine's buffer API (`JsRealm`), never through script. In C#:

| IDL type | C# type | From script |
|---|---|---|
| `ArrayBuffer`, `SharedArrayBuffer`, `DataView` | `Memory<byte>` | a copy of the bytes the buffer or view covers at the call; `ArrayBuffer` rejects a shared buffer and a view, `SharedArrayBuffer` needs one |
| a typed array (`Uint8Array`, `Float32Array`, ...) | `Memory<T>` of the element type | the script's own bytes, not a copy, and only that element type (a `Float64Array` for `Float32Array` is a `TypeError` naming the member and argument) |
| `ArrayBufferView`, `BufferSource`, `AllowSharedBufferSource` (unions of the above) | `object` | an internal byte view over the script's own bytes; it is what `Blob`, `TextDecoder`, `Response`, `WebSocket.send`, `crypto.getRandomValues` and `SubtleCrypto` accept |

A typed-array argument is written to in place (`TextEncoder.encodeInto`), as is the byte view `crypto.getRandomValues` fills and returns (the same object the caller passed, as the specification says). The memory is the engine's block and is valid for the call only: do not keep it. A detached buffer and a view that is out of bounds hold no bytes (Web IDL "get a copy of the bytes held by the buffer source", ECMA-262 IsViewOutOfBounds): they read as empty and are never an error. A result becomes a new `ArrayBuffer` (a `Uint8Array` for a `DataView` type, a typed array of the element type for a typed-array type).

For a recorded run the writes made through the aliased memory are logged when the member returns; the engine's rule for replay is in its host API notes (a write after the member returns must go through `WriteBytes`). Shared buffers are read as any shared memory is: another agent may write while a member reads.

## Script results that are callbacks, callback interfaces and dictionaries

A delegate handed back to script becomes the script function it was made from when it came from the same realm (`customElements.get(name) === Class`), else a function that converts the arguments, calls the delegate and converts the result. A dictionary result becomes a plain object with the members that have a value. A C# object implementing a callback interface cannot be handed to script yet.

## Collections: iterable, maplike, setlike

- **Pair iterables** use `iface.PairIterable` with a read at an index. `PairCursor<TKey, TValue>` keeps one enumerator per source where the last read stopped, so iterating n pairs costs n steps; a read at another index, or after the collection changed (its enumerator throws), starts again, so each step answers with the pair now at that index (Web IDL 3.7.9 reads the list live). A source whose enumerator is a snapshot must re-read when it changes: `Headers` does, by a version counter on its list (observed in Chrome: pairs appended while iterating are visited).
- **Setlike and maplike** keep their state in the C# object. `size`, `has`, `get`, `set`, `add`, `delete` and `clear` call the C# members. `entries`, `keys`, `values` and `forEach` work over the entries as of the call: the realm builds a `Set` or `Map` from them and hands out the engine's own iterator, so the iterators are real `Set`/`Map` iterators, `keys`, `values` and `@@iterator` of a setlike are one function, and `@@iterator` of a maplike is `entries`.
- **Sequence arguments** are not closed on a conversion error: Web IDL 3.2.21.1 converts the items without `IteratorClose`, and Chrome for Testing (156) does not call `return()` for `new Headers`, `new URLSearchParams`, `new Blob` or a transfer list.

## `any` and `undefined`

An `any` argument reads script `undefined` as C# `null`. The operations that clone or store the value keep it apart (`Conv.AnyKeepUndefined`): the table is `s_keepUndefinedMembers` in the generator (`structuredClone`, the `postMessage` family, `history.pushState`/`replaceState`, `IDBObjectStore.put`/`add`, `IDBCursor.update`). There the C# value is `UndefinedValue.Instance`, which clones and stores as `undefined` and converts back to `undefined`. Plain C# data converts to script the way a clone delivers it (`Out.Any`): lists to arrays, string-keyed dictionaries to objects, other dictionaries to `Map`, sets to `Set`, dates to `Date`, byte arrays to `ArrayBuffer`.

## Members defined on first use

`InterfaceBinding.OnFirstInstance` (set from the generator's `s_firstInstance` table) defines members that are not in the IDL and are numerous: the property attributes of `CSSStyleProperties` (`el.style.backgroundColor`, `webkitMask`, `background-color`; CSSOM 6.7.1), one accessor per entry of `CssPropertyNames.All`, defined when the realm first wraps a style declaration, for declarations and computed style alike.

## Structured clone

`structuredClone`, `postMessage` of every kind, `history.pushState` and IndexedDB records go through `ScriptCloneHost` (`Hosting/`), the realm's half of HTML 2.7: a script object graph is serialized by the engine (`ScriptEngine.Serialize`) with the host hook for platform objects (`IStructuredCloneHost`); a platform object that is the value itself is serialized by the C# serializer. Both use `PlatformCloneState` for the serializable platform types: `Blob`, `File`, `FileList`, `DOMRect`, `DOMRectReadOnly`, `DOMPoint`, `DOMPointReadOnly`, `DOMException`. A `MessagePort` in the transfer list moves with `Transfer`/`ReceiveTransfer`; an `ArrayBuffer` in it is detached by the engine. The engine's `DataCloneError` becomes the platform `DOMException`. `DOMMatrix`, `DOMQuad` and `ImageData` have no behaviour yet and so no clone state.

IndexedDB stores the engine's `SerializedValue` bytes (`ScriptIdbValueModel`); a record of plain C# data keeps the compact plain encoding and reads back as C# values, and the two encodings read by their magic.

## The browser backend's surface

`dotnet run --project tools/IdlGen -- surface --backend browser --src src/RecursiveAI.OneWebRuntime.Browser` emits the same public surface for the browser package (`docs/browser.md`): the same types and members, but each attribute, operation and constructor that no hand-written browser code implements forwards to the page (`Js.Get`, `Js.Set`, `Js.Invoke`, `Js.Construct`, with `Js.Arg` converting arguments), dictionaries write themselves into a plain object (`IJsDictionary`), and a `Registry.Register<Group>` per spec group tells the runtime how to make the C# object for a page object. Each group is a bit of the `WebGroups` flags, in the order of a list in `tools/IdlGen/SurfaceEmitter.Browser.cs`: programs keep these values as compiled constants, so a new group is appended (the generator stops otherwise). `WebGroups.All` keeps the value it had in 1.0 and registering it registers every group. Hand-written browser partials (the `Dom/EventTarget.cs` listeners) take over members exactly as they do for the engine, found by the same scan of the project outside `Generated/`. The script bindings (`*.js.g.cs`) are not emitted, and the custom element reactions bracket is not generated (the page runs reactions). Members whose types are not forwarded yet keep the not-implemented body; `Generated/COVERAGE.md` counts them. `surface --backend browser --check` is the drift check, run beside the engine's in CI.
