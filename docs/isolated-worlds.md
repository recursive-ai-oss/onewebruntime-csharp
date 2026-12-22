# Isolated worlds

A host can run its own scripts over a document without the page seeing them. Each isolated world is a second JavaScript realm on the
document's engine and event loop: the same DOM, separate globals. Browser extensions and automation tools work this way.

```csharp
ScriptWorld world = context.GetOrCreateIsolatedWorld("helper");   // context is the document's ScriptingContext

world.AddFunction("report", 1, (_, args) =>                      // only this world sees `report`
{
    Console.WriteLine(args[0].AsString);
    return JsValue.Undefined;
});

JsValue count = world.Evaluate("document.querySelectorAll('a').length");

JsValue read = world.Evaluate("(element) => element.textContent");
JsValue text = world.Call(read, JsValue.Undefined, context.MainWorld.Evaluate("document.body"));

JsValue later = await world.AwaitAsync(world.Evaluate("new Promise(r => setTimeout(() => r('done'), 10))"));
```

Use a world on the event-loop thread. Worlds live as long as their `ScriptingContext`: after a navigation, create them again.

## The host API

| Member | Does |
|---|---|
| `ScriptingContext.MainWorld` | The page's own world, with the same methods |
| `ScriptingContext.GetOrCreateIsolatedWorld(name)`, `IsolatedWorlds` | Worlds by name, several per document |
| `ScriptWorld.Evaluate(source, name)` | Runs a classic script; an exception goes to the caller, not to the document |
| `ScriptWorld.Call(function, thisValue, args)` | Calls a function of the world |
| `ScriptWorld.AwaitAsync(value)` | Waits for a promise |
| `ScriptWorld.Wrap(node)`, `Adopt(value)` | The world's own object for a node, or for a node held in another world |
| `ScriptWorld.AddFunction(name, length, function)` | A global function that calls C# |
| `ScriptWorld.Realm` | The `WebRealm`, for direct engine operations |

A handle to an object is its `JsValue`; holding the value keeps the object alive.

## What is shared and what is not

Shared: the document, layout and computed style, events, the event loop and its microtask queue, storage, history and the location.

Per world:

- Globals, built-ins and prototypes, expandos on nodes, module maps.
- Event listeners receive each event with their own world's objects. Event handler attributes set from script (`element.onclick = f`) are
  separate in each world. Content attributes (`onclick="…"`) belong to the page.
- A script value held by the platform, such as `CustomEvent.detail`, `history.state` or a message's `data`, reads in another world as a
  structured clone. Nodes inside it stay the same nodes. A value that cannot be cloned reads as `null`.
- A string passed to `setTimeout` or `setInterval` runs in the world that set the timer.
- `window.customElements` is `null` in an isolated world, and `define` fails on any registry there. Elements show the built-in interface,
  not the page's class.

`Call` and `Adopt` refuse a plain object or function of another world. An object with a null prototype belongs to no world and is passed as
it is.

## Differences from browsers

- An uncaught error or unhandled rejection of an isolated world fires no `error` or `unhandledrejection` event, in any world. It is written
  to the console. A thrown primitive cannot be attributed to a world and is reported like the page's own.
- Errors of the page are also dispatched to listeners of isolated worlds.
- All worlds write to the one host console.
