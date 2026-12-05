using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// Compiles the source of an event handler content attribute into a function (HTML §8.1.8.1 "getting the current value of the event
/// handler", steps 3 and 4): a sloppy function named after the attribute, with the parameter <c>event</c> (five parameters for
/// <c>onerror</c> on a Window), whose scope chain is the element, then its form owner, then its document, then the global.
/// </summary>
/// <remarks>
/// The body is checked on its own through the realm's <c>Function</c> constructor, so text that closes the function early is a syntax
/// error, as it is in a browser. The function itself is evaluated under the document's URL, so errors report that name and the line within
/// the attribute value (line 1 is the first line of the attribute text). Event-loop thread only.
/// </remarks>
internal static class EventHandlerCompiler
{
    private sealed class RealmState(JsValue functionConstructor)
    {
        public JsValue FunctionConstructor { get; } = functionConstructor;
    }

    private static readonly ConditionalWeakTable<WebRealm, RealmState> s_states = new();

    /// <summary>Compiles <paramref name="body"/>; throws a <see cref="JsException"/> when it is not a valid function body.</summary>
    /// <param name="realm">The realm of the element's document.</param>
    /// <param name="fileName">The document URL, for error reports.</param>
    /// <param name="type">The event type, without <c>on</c>.</param>
    /// <param name="fiveParameters">Whether the handler takes the <c>onerror</c> signature of a Window.</param>
    /// <param name="body">The attribute value.</param>
    /// <param name="element">The element the attribute is on.</param>
    public static JsValue Compile(WebRealm realm, string fileName, string type, bool fiveParameters, string body, Element element)
    {
        JsRealm js = realm.Js;
        RealmState state = s_states.GetValue(realm, r => new RealmState(r.Js.Get(r.Js.Global, "Function")));
        string parameters = fiveParameters ? "event, source, lineno, colno, error" : "event";
        // ECMA-262 CreateDynamicFunction parses the parameters and the body separately; doing it first rejects injected text.
        js.Construct(state.FunctionConstructor, JsValue.FromString(parameters), JsValue.FromString(body));

        JsObject scope = js.NewObject(null);
        js.Set(scope, "d", realm.Wrap(element.Ctx.Wrap(element.Ctx.Document.Root) as Document));
        js.Set(scope, "f", FormOwnerOf(element) is { } form ? realm.Wrap(form) : JsValue.FromObject(js.NewObject(null)));
        js.Set(scope, "e", realm.Wrap(element));
        string source = "(function(){with(this.d){with(this.f){with(this.e){return function on" + type + "(" + parameters + "){" + body + "\n}}}}})";
        JsValue outer = js.Evaluate(source, fileName);
        return js.Call(outer, JsValue.FromObject(scope));
    }

    // HTML §8.1.8.1: the form owner of a form-associated element sits in the scope chain between the element and the document.
    private static HTMLFormElement? FormOwnerOf(Element element) => element switch
    {
        HTMLButtonElement b => b.Form,
        HTMLFieldSetElement f => f.Form,
        HTMLInputElement i => i.Form,
        HTMLObjectElement o => o.Form,
        HTMLOutputElement o => o.Form,
        HTMLSelectElement s => s.Form,
        HTMLTextAreaElement t => t.Form,
        _ => null,
    };
}
