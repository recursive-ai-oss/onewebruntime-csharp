# Custom elements

How custom elements (HTML Standard §4.13) work in OneWebRuntime: one registry, one set of rules, a class written in JavaScript or in C#. The mutable layer of OneHtml owns the registry, element states, upgrades, the reaction queues and the form-associated bookkeeping (see its `custom-elements.md`). This library adds the platform objects, the two kinds of class, and the seams to the event loop and the bindings.

## Writing a custom element in C#

```csharp
public sealed class RatingStars : CustomElement
{
    public RatingStars()
    {
        Value = 3;
    }

    public int Value { get; private set; }

    protected override void OnConnected() { /* start listening */ }
    protected override void OnAttributeChanged(string name, string? oldValue, string? newValue, string? ns) { /* re-render */ }
}

window.CustomElements.Define("rating-stars", () => new RatingStars(),
    new CustomElementOptions { ObservedAttributes = ["value", "max"] });
```

- `CustomElement` is an `HTMLElement` whose lifecycle callbacks are overridable: `OnConnected`, `OnDisconnected`, `OnAdopted`, `OnAttributeChanged`, and for form-associated classes `OnFormAssociated`, `OnFormDisabled`, `OnFormReset`, `OnFormStateRestore`. A class that customizes a built-in (`class FancyButton : HTMLButtonElement`) implements `ICustomElement` instead (all its methods have empty defaults) and is defined with `CustomElementOptions.Extends = "button"`.
- `CustomElementRegistry.Define<T>(name, create, options)` takes a factory, `() => new T()`, rather than a `new()` constraint: the call is free of reflection and an exception thrown by the constructor reaches the caller unwrapped. A class can be defined once; `name` follows the specification's validity rules.
- `CustomElementOptions` is what a script class declares with static properties: `ObservedAttributes`, `FormAssociated`, `DisableInternals`, `DisableShadow`, `Extends`. It is read once, when the class is defined.
- Elements of the class come from markup, `createElement`, `innerHTML`, `cloneNode` and `upgrade`, in the same order as for a script class. `registry.Get(name)` returns a delegate that makes a new element. The object a constructor runs on is already bound to its element, so the constructor can read attributes, attach a shadow root and call `AttachInternals()`. Do not `new` the class directly: that object belongs to no element.
- A class defined in C# is also an `HTMLElement` subclass for script: `document.createElement('rating-stars')` returns the same C# object, and script sees the members the generated bindings expose for `HTMLElement`.
- **Limit.** An element is upgraded to a C# class only if no object stands for it yet. An object that already exists as a plain `HTMLElement` (an earlier query returned it) cannot change class in .NET; its upgrade fails (state `failed`) and the exception is reported. Define classes before code looks the elements up. For script classes the wrapper's prototype is replaced, so the same situation works.

## Reactions: the `[CEReactions]` bracket

`CustomElementsHost.EnterReactions()` is the bracket the specification puts around every operation whose IDL carries `[CEReactions]`: it pushes an element queue, and disposing it pops the queue and runs the queued reactions. Generated bindings call it around those operations, and so does the C# surface for members with the extended attribute. The host sets `AutomaticReactionScopes` off on the mutable layer's registry so the bracket is the only way a queue opens; a mutation made outside any bracket puts its element on the backup element queue and a microtask on the document's queue (`IMicrotasks`) processes it, as the specification says for changes made outside `[CEReactions]` operations.

Exceptions from a constructor or a callback go to `CustomElementsHost.ExceptionReporter` ("report an exception"); the other reactions still run. Until the event loop installs its own, the default writes an error to the host console.

"Perform a microtask checkpoint" before a parser-created element is constructed runs only while `ScriptStackIsEmpty()` is true.

## Script classes

`CustomElementsHost.DefineFromScript(realm, name, constructor, extends)` reads the class the way `define` does: `prototype` (an object), the four lifecycle callbacks from the prototype, `observedAttributes` when `attributeChangedCallback` exists, `disabledFeatures`, `formAssociated` and, for form-associated classes, the four form callbacks. The reads happen inside the registry's "element definition is running" window, in that order, once. A callback that is not callable is a `TypeError`. Callbacks run with the element's wrapper as `this` and the specification's arguments.

The generated bindings wire three things:

- `CustomElementRegistry.define` passes the raw class value to `DefineFromScript` (the generic conversion of a callback to a C# delegate would lose the class's properties); `get`, `getName` and `whenDefined` use `GetForScript`, `GetNameForScript` and `ClassValueOf`.
- The constructors of `HTMLElement` and of every interface a customized built-in can extend call `ConstructForScript(realm, newTarget, activeFunction, validLocalNames)`: it implements HTML §3.2.8.1 (the registry lookup by constructor, the `Illegal constructor` cases, the construction stack and the "already constructed" marker) and returns the element. The binding then sets the prototype of that element's wrapper from `newTarget.prototype`, for an element being upgraded as well.
- Every `[CEReactions]` operation calls `EnterReactions()`.

## The DOM bridge

`IDomBridge` is what custom elements need from the document's DOM behaviour: the object of a node (`TryGetElement`, `GetElement`), binding a freshly constructed C# object to its node (`Bind`), `NodeOf`, `Wrap`, a static `NodeList`, and firing an event. `DomHost` implements it. A script environment creates its `DomHost` and joins it to its event loop (`AttachLoop`); the host's `CustomElements` (null for a document with no loop, which has no registry) is then created on first use, drains the backup element queue through the loop's microtask queue and reports exceptions through the loop. `Window.CustomElements` and `Element.CustomElementRegistry` return its registry. When a C# class is constructed the registry makes the `HTMLElement` base class constructor offer its object to the pending construction (`ElementConstruction`), so the object is bound before the class's own constructor body runs.

## ElementInternals

`HTMLElement.AttachInternals()` returns an `ElementInternals` over the mutable layer's: `States` (a `CustomStateSet`; `:state()` sees changes after the next commit), `SetFormValue`, `Validity`, `ValidationMessage`, `WillValidate`, `SetValidity`, `CheckValidity`, `ReportValidity` (fires a cancelable `invalid` event at the element; there is no validation UI to show), `Form`, `Labels` and `ShadowRoot`.

- `ShadowRoot` returns the element's shadow root (open or closed) when the root was attached while the element was being constructed or after; a root that was there before the class's constructor ran is not available (DOM "available to element internals").
- `SetFormValue` takes strings; `File` and `FormData` values arrive with the File API.
- `Labels` follows the "labeled control" rules for `label` elements in the element's tree.
- Role and ARIA reflection (`ARIAMixin` on `ElementInternals`) is not generated yet: the IDL file is not in the generated set.

## Not done

- `adoptedCallback` and `connectedMoveCallback`: the mutable layer cannot adopt between documents or move nodes yet, so neither is ever called.
- Scoped registries (`new CustomElementRegistry()`, `initialize`, shadow-root registries).
- `Window.customElements` and `Element.customElementRegistry` are wired by the window and DOM behaviour.

## Promises, errors and ARIA

- **`whenDefined`** follows the promise map of HTML 4.13.4: one promise per name that is not defined yet (the same object each call), settled by the `define` that defines it, so its reactions run in the microtask checkpoint that follows `define`; an invalid name or a name already defined gives a new, already settled promise. The tasks it returns carry `ImmediatePromiseState` (see `docs/event-loop.md`): the promise bridge settles such a task in the call or task that completes it, and converts it to the same promise every time.
- **A failed construction** leaves an element in the `failed` state, which is an `HTMLUnknownElement`, and reports the error through the window's `error` event: the event's `error` is the `DOMException` (or the `TypeError`) itself, so `window.onerror` sees its name.
- **`define` reads `connectedMoveCallback`** between `disconnectedCallback` and `adoptedCallback`, as the specification orders the reads; `moveBefore()` is not implemented, so nothing calls it yet.
- **`ElementInternals` ARIA members** (`role`, `ariaLabel`, ...) hold default values in the internals and never touch the element's content attributes; the same members on `Element` reflect the attributes and enqueue `attributeChanged`. Element and element-list members (`ariaActiveDescendantElement`, `ariaControlsElements`) follow the attr-associated element rules; the lists are not frozen arrays in script yet.
- **`setFormValue`** accepts a string, a `File` or a `FormData`; a `FormData` contributes its own entries to the form's entry list, the others go under the element's `name`.
- A customized built-in may extend `HTMLElement` for the elements whose interface is plain `HTMLElement` (`abbr`, `section`, ...).
