using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// A custom element definition whose class is a C# class (HTML 4.13.3 "custom element definition"). The mutable layer's registry owns the
/// checks and the reactions; this class supplies the constructor and runs the class's lifecycle methods.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class ClrDefinition : Mut.CustomElementDefinition, IConstructible
{
    private readonly CustomElementsHost _host;
    private readonly Func<HTMLElement> _factory;
    private readonly CustomElementOptions _options;
    private readonly object _identity;
    private CustomElementConstructor? _constructor;

    public ClrDefinition(CustomElementsHost host, string name, object identity, Func<HTMLElement> factory, CustomElementOptions options)
        : base(name, options.Extends)
    {
        _host = host;
        _identity = identity;
        _factory = factory;
        _options = options;
    }

    public override IReadOnlyCollection<string> ObservedAttributes => _options.ObservedAttributes;

    public override CustomElementCallbacks Callbacks
    {
        get
        {
            // A C# class cannot be asked which methods it overrides without reflection, so every callback is declared and the method
            // does nothing unless overridden. adoptedCallback is left out until the mutable layer can adopt between documents.
            var all = CustomElementCallbacks.Connected | CustomElementCallbacks.Disconnected | CustomElementCallbacks.AttributeChanged;
            if (_options.FormAssociated)
            {
                all |= CustomElementCallbacks.FormAssociated | CustomElementCallbacks.FormReset
                    | CustomElementCallbacks.FormDisabled | CustomElementCallbacks.FormStateRestore;
            }

            return all;
        }
    }

    public override bool DisableInternals => _options.DisableInternals;

    public override bool DisableShadow => _options.DisableShadow;

    public override bool FormAssociated => _options.FormAssociated;

    public override object ConstructorIdentity => _identity;

    /// <summary>The class's constructor as the web platform's <c>CustomElementConstructor</c>: calling it makes a new element (HTML 3.2.8.1 with an empty construction stack).</summary>
    public CustomElementConstructor Constructor => _constructor ??= Instantiate;

    private HTMLElement Instantiate()
    {
        MutableNode node;
        using (_host.EnterReactions())
        {
            node = Construct(_host.Document);
        }

        return _host.Bridge.GetElement(node);
    }

    /// <inheritdoc />
    public override MutableNode Construct(MutableDocument document)
    {
        // HTML 3.2.8.1: the HTMLElement constructor part runs first and yields the element (a new one, or the one being upgraded);
        // the class's own constructor body then runs with the object already bound to it.
        var node = _host.Core.ConstructHtmlElement(this);
        _host.NoteShadowBeforeConstruction(node);
        if (_host.Bridge.TryGetElement(node) is not null)
        {
            throw new InvalidOperationException(
                "Cannot upgrade '" + node.LocalName + "' to a C# class: the element already has an object of another class. "
                + "Define the class before any code touches elements of that name.");
        }

        ElementConstruction.Construct(_host, node, _factory);
        return node;
    }

    private ICustomElement? Target(MutableNode element) => _host.Bridge.TryGetElement(element) as ICustomElement;

    public override void Connected(MutableNode element) => Target(element)?.ConnectedCallback();

    public override void Disconnected(MutableNode element) => Target(element)?.DisconnectedCallback();

    public override void Adopted(MutableNode element, MutableDocument oldDocument, MutableDocument newDocument)
    {
        // The element's object moved with it, so it is found through the document it is in now.
        if (DomHost.For(newDocument) is { } target && target.Wrap(element) is ICustomElement custom)
        {
            custom.AdoptedCallback(
                DomHost.For(oldDocument)?.DocumentObject ?? target.DocumentObject,
                target.DocumentObject);
        }
    }

    public override void AttributeChanged(MutableNode element, string localName, string? oldValue, string? newValue, AttributeNamespace ns) =>
        Target(element)?.AttributeChangedCallback(localName, oldValue, newValue, NamespaceUri(ns));

    public override void FormAssociatedCallback(MutableNode element, MutableNode form) =>
        Target(element)?.FormAssociatedCallback(form.IsNull ? null : _host.Bridge.Wrap(form) as HTMLFormElement);

    public override void FormReset(MutableNode element) => Target(element)?.FormResetCallback();

    public override void FormDisabled(MutableNode element, bool disabled) => Target(element)?.FormDisabledCallback(disabled);

    public override void FormStateRestore(MutableNode element, object? state, string mode) =>
        Target(element)?.FormStateRestoreCallback(state as string, mode);

    internal static string? NamespaceUri(AttributeNamespace ns) => ns switch
    {
        AttributeNamespace.None => null,
        AttributeNamespace.XLink => "http://www.w3.org/1999/xlink",
        AttributeNamespace.Xml => "http://www.w3.org/XML/1998/namespace",
        AttributeNamespace.Xmlns => "http://www.w3.org/2000/xmlns/",
        _ => null,
    };
}
