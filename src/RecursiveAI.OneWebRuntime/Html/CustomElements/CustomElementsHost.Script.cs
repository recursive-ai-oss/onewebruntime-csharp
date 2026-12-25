using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The script-facing entry points of the registry: what the generated <c>CustomElementRegistry</c> and <c>HTMLElement</c> bindings call.</summary>
internal sealed partial class CustomElementsHost
{
    /// <summary>
    /// <c>customElements.define(name, constructor, options)</c> for a script class. The binding passes the raw class value, because the
    /// definition reads the class's own properties and the generic conversion to a C# delegate would lose them. The binding brackets the
    /// call with <see cref="EnterReactions"/> itself, as for every <c>[CEReactions]</c> operation.
    /// </summary>
    /// <param name="registry">The registry to define in.</param>
    /// <param name="realm">The realm of the registry's window.</param>
    /// <param name="name">The tag name, or the <c>is</c> value of a customized built-in.</param>
    /// <param name="constructor">The class.</param>
    /// <param name="extends"><c>options.extends</c>, or null.</param>
    public void DefineFromScript(Mut.CustomElementRegistry registry, WebRealm realm, string name, JsValue constructor, string? extends)
    {
        ArgumentNullException.ThrowIfNull(realm);
        ArgumentNullException.ThrowIfNull(name);

        if (realm.IsIsolated)
        {
            throw new Dom.DomException("Custom elements cannot be defined from an isolated world.", "NotSupportedError");
        }

        // Web IDL: the argument must be a constructor. The engine has no IsConstructor query yet, so a callable object is accepted here
        // and a non-constructor fails when it is first constructed.
        if (constructor.AsObject is not { } classObject || !JsRealm.IsCallable(constructor))
        {
            throw realm.Js.NewException("TypeError", "CustomElementRegistry.Define: argument 2 is not a constructor.");
        }

        var definition = new ScriptDefinition(this, realm, name, classObject, extends);
        try
        {
            NoteDefinition(definition);
            registry.Define(definition);
        }
        catch (Mut.DomException e)
        {
            throw e.Kind == Mut.DomExceptionKind.TypeError ? realm.Js.NewException("TypeError", e.Message) : DomException.Translate(e);
        }
    }

    /// <summary><c>customElements.get(name)</c> for script: the class value, or undefined. A C#-defined element yields undefined: its constructor is a delegate, not a script class.</summary>
    public JsValue GetForScript(string name) => Core.Get(name) is ScriptDefinition s ? s.ClassValue : JsValue.Undefined;

    /// <summary><c>customElements.getName(constructor)</c> for script: the name the class is defined under, or null.</summary>
    public string? GetNameForScript(JsValue constructor) => constructor.AsObject is { } o ? Core.GetName(o) : null;

    /// <summary>The value a <c>whenDefined</c> promise resolves with for <paramref name="definition"/>.</summary>
    public static JsValue ClassValueOf(Mut.CustomElementDefinition definition) =>
        definition is ScriptDefinition s ? s.ClassValue : JsValue.Undefined;
}
