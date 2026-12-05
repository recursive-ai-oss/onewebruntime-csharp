using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The lifecycle callbacks of a custom element class (HTML 4.13.6 "custom element reactions"), for a C# class registered with
/// <see cref="CustomElementRegistry.Define{T}(string, Func{T}, CustomElementOptions?)"/>. Every method has an empty default: implement the
/// ones the class needs. Derive from <see cref="CustomElement"/> for an autonomous custom element; a class that customizes a built-in
/// element (<c>class FancyButton : HTMLButtonElement</c>) implements this interface directly.
/// </summary>
/// <remarks>
/// Threading: called on the event-loop thread, in the order the specification queues reactions: when the registry runs the queue of the
/// operation that caused them (insertion, removal, attribute change, upgrade, form changes). An exception a callback throws is reported
/// through the document's "report an exception" and does not stop the other reactions.
/// </remarks>
public interface ICustomElement
{
    /// <summary><c>connectedCallback</c>: the element was inserted into a document or shadow tree that is connected.</summary>
    void ConnectedCallback()
    {
    }

    /// <summary><c>disconnectedCallback</c>: the element was removed from a connected tree.</summary>
    void DisconnectedCallback()
    {
    }

    /// <summary><c>adoptedCallback</c>: the element moved to another document. Called when <c>adoptNode</c> or an insertion moves the element into another document (DOM adopt, step 4).</summary>
    /// <param name="oldDocument">The document the element came from.</param>
    /// <param name="newDocument">The document it is in now.</param>
    void AdoptedCallback(Document oldDocument, Document newDocument)
    {
    }

    /// <summary><c>attributeChangedCallback</c>: an attribute named in <see cref="CustomElementOptions.ObservedAttributes"/> was added, changed (also to the same value) or removed.</summary>
    /// <param name="name">The attribute's local name.</param>
    /// <param name="oldValue">The value before; null when the attribute was added.</param>
    /// <param name="newValue">The value after; null when the attribute was removed.</param>
    /// <param name="namespaceUri">The attribute's namespace URI, or null.</param>
    void AttributeChangedCallback(string name, string? oldValue, string? newValue, string? namespaceUri)
    {
    }

    /// <summary><c>formAssociatedCallback</c>: the form owner of a form-associated element changed.</summary>
    /// <param name="form">The new form owner, or null.</param>
    void FormAssociatedCallback(HTMLFormElement? form)
    {
    }

    /// <summary><c>formDisabledCallback</c>: the element was disabled or enabled, directly or through a <c>fieldset</c> ancestor.</summary>
    /// <param name="disabled">The new disabled state.</param>
    void FormDisabledCallback(bool disabled)
    {
    }

    /// <summary><c>formResetCallback</c>: the form owner was reset.</summary>
    void FormResetCallback()
    {
    }

    /// <summary><c>formStateRestoreCallback</c>: the host restores the element's state (history navigation, autofill).</summary>
    /// <param name="state">The state the element gave to <see cref="ElementInternals.SetFormValue(string?, string?)"/>.</param>
    /// <param name="mode"><c>restore</c> or <c>autocomplete</c>.</param>
    void FormStateRestoreCallback(string? state, string mode)
    {
    }
}

/// <summary>
/// Base class of a C# autonomous custom element: an <see cref="HTMLElement"/> whose lifecycle callbacks are overridable methods. Register it
/// with <see cref="CustomElementRegistry.Define{T}(string, Func{T}, CustomElementOptions?)"/>; the registry then creates it for the tag from markup,
/// <c>createElement</c>, <c>innerHTML</c> and upgrades, the same way it creates a class written in script.
/// </summary>
/// <remarks>
/// <para>The constructor runs with the element already created and bound to this object, so it can read and set attributes and attach a
/// shadow root. As in script, it must not add children or attributes in the constructor of an element that is created by
/// <c>createElement</c> (the specification makes that an error for those results); do such work in
/// <see cref="OnConnected"/>.</para>
/// <para>Create instances through the document (<c>CreateElement</c>, markup) or the constructor delegate that
/// <see cref="CustomElementRegistry.Get"/> returns; calling <c>new</c> on the class directly yields an object that belongs to no element.</para>
/// </remarks>
public abstract class CustomElement : HTMLElement, ICustomElement
{
    /// <summary>Creates the object; derived constructors chain to it.</summary>
    protected CustomElement()
    {
    }

    /// <inheritdoc cref="ICustomElement.ConnectedCallback"/>
    protected virtual void OnConnected()
    {
    }

    /// <inheritdoc cref="ICustomElement.DisconnectedCallback"/>
    protected virtual void OnDisconnected()
    {
    }

    /// <inheritdoc cref="ICustomElement.AdoptedCallback"/>
    protected virtual void OnAdopted(Document oldDocument, Document newDocument)
    {
    }

    /// <inheritdoc cref="ICustomElement.AttributeChangedCallback"/>
    protected virtual void OnAttributeChanged(string name, string? oldValue, string? newValue, string? namespaceUri)
    {
    }

    /// <inheritdoc cref="ICustomElement.FormAssociatedCallback"/>
    protected virtual void OnFormAssociated(HTMLFormElement? form)
    {
    }

    /// <inheritdoc cref="ICustomElement.FormDisabledCallback"/>
    protected virtual void OnFormDisabled(bool disabled)
    {
    }

    /// <inheritdoc cref="ICustomElement.FormResetCallback"/>
    protected virtual void OnFormReset()
    {
    }

    /// <inheritdoc cref="ICustomElement.FormStateRestoreCallback"/>
    protected virtual void OnFormStateRestore(string? state, string mode)
    {
    }

    void ICustomElement.ConnectedCallback() => OnConnected();

    void ICustomElement.DisconnectedCallback() => OnDisconnected();

    void ICustomElement.AdoptedCallback(Document oldDocument, Document newDocument) => OnAdopted(oldDocument, newDocument);

    void ICustomElement.AttributeChangedCallback(string name, string? oldValue, string? newValue, string? namespaceUri) =>
        OnAttributeChanged(name, oldValue, newValue, namespaceUri);

    void ICustomElement.FormAssociatedCallback(HTMLFormElement? form) => OnFormAssociated(form);

    void ICustomElement.FormDisabledCallback(bool disabled) => OnFormDisabled(disabled);

    void ICustomElement.FormResetCallback() => OnFormReset();

    void ICustomElement.FormStateRestoreCallback(string? state, string mode) => OnFormStateRestore(state, mode);
}

/// <summary>What the class of a C# custom element declares at definition time, where a script class declares it with static properties.</summary>
/// <remarks>The values are read once, when the class is defined (HTML 4.13.4 <c>define</c>, steps 14 to 19); changing them afterwards has no effect.</remarks>
public sealed class CustomElementOptions
{
    /// <summary>The local name of the built-in element a customized built-in extends (<c>"button"</c>); null (the default) for an autonomous custom element.</summary>
    public string? Extends { get; init; }

    /// <summary>The attribute local names whose changes call <c>AttributeChangedCallback</c> (script: <c>static observedAttributes</c>). Default: none.</summary>
    public IReadOnlyCollection<string> ObservedAttributes { get; init; } = [];

    /// <summary>Whether the elements are form-associated: they get a form owner, the form callbacks and the form members of <see cref="ElementInternals"/> (script: <c>static formAssociated</c>). Default false.</summary>
    public bool FormAssociated { get; init; }

    /// <summary>Whether <c>attachInternals()</c> throws <c>NotSupportedError</c> (script: <c>disabledFeatures</c> contains <c>"internals"</c>). Default false.</summary>
    public bool DisableInternals { get; init; }

    /// <summary>Whether <c>attachShadow()</c> throws <c>NotSupportedError</c> (script: <c>disabledFeatures</c> contains <c>"shadow"</c>). Default false.</summary>
    public bool DisableShadow { get; init; }
}
