using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// What custom elements need from the DOM behaviour of one document: the platform object of a node, and the few DOM operations the HTML
/// Standard's custom element algorithms perform on objects. The document's DOM host implements it; custom elements never reach into the
/// node table themselves.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal interface IDomBridge
{
    /// <summary>The object already made for <paramref name="node"/>, or null when none exists yet.</summary>
    HTMLElement? TryGetElement(MutableNode node);

    /// <summary>The object of an element node, made on first use with the class its interface calls for (a plain <c>HTMLElement</c> for an autonomous custom element).</summary>
    HTMLElement GetElement(MutableNode node);

    /// <summary>
    /// Makes <paramref name="element"/>, an object a C# custom element class just constructed, the object of <paramref name="node"/>. Called once
    /// per element, before the class's constructor body runs; the host must also set <see cref="HTMLElement.CustomElementsHost"/>.
    /// </summary>
    void Bind(HTMLElement element, MutableNode node);

    /// <summary>The mutable node behind a platform object.</summary>
    MutableNode NodeOf(Node node);

    /// <summary>The object of any node (a shadow root, a form), or null for the null node.</summary>
    Node? Wrap(MutableNode node);

    /// <summary>A static <c>NodeList</c> of the given nodes, in order.</summary>
    NodeList CreateNodeList(IReadOnlyList<MutableNode> nodes);

    /// <summary>"Fire an event" named <paramref name="type"/> at <paramref name="target"/>; returns false when a listener cancelled it.</summary>
    bool FireEvent(Node target, string type, bool bubbles, bool cancelable);
}

/// <summary>
/// The pending binding of a C# custom element object to the element the registry is making for it. The registry sets it around the
/// class's constructor; <see cref="PlatformObject"/>'s constructor offers each new object to <see cref="Intercept"/>.
/// </summary>
internal static class ElementConstruction
{
    [ThreadStatic]
    private static Pending? s_pending;

    private sealed class Pending(CustomElementsHost host, MutableNode node)
    {
        public readonly CustomElementsHost Host = host;
        public readonly MutableNode Node = node;
        public bool Bound;
    }

    /// <summary>Offered every new platform object; binds the first <c>HTMLElement</c> made while a construction is pending.</summary>
    internal static void Intercept(PlatformObject created)
    {
        if (s_pending is not { Bound: false } pending || created is not HTMLElement element)
        {
            return;
        }

        pending.Bound = true;
        element.CustomElementsHost = pending.Host;
        pending.Host.Bridge.Bind(element, pending.Node);
    }

    /// <summary>Runs <paramref name="make"/>, which must construct exactly one element object, and returns it bound to <paramref name="node"/>.</summary>
    internal static T Construct<T>(CustomElementsHost host, MutableNode node, Func<T> make)
        where T : HTMLElement
    {
        var saved = s_pending;
        var pending = new Pending(host, node);
        s_pending = pending;
        try
        {
            var element = make();
            if (!pending.Bound)
            {
                throw new InvalidOperationException(
                    "The custom element class did not construct an HTMLElement: its constructor must chain to HTMLElement's.");
            }

            return element;
        }
        finally
        {
            s_pending = saved;
        }
    }
}
