using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// A custom element definition whose class is a script class (HTML 4.13.4 <c>define</c>). The class's declarations are read, once and in
/// the specification's order, when the mutable layer's registry reads the definition inside <c>define</c>, so a getter that throws or
/// reenters sees the "element definition is running" flag.
/// </summary>
/// <remarks>Threading: event-loop thread only, in the realm that defined the class.</remarks>
internal sealed class ScriptDefinition : Mut.CustomElementDefinition, IConstructible
{
    private readonly CustomElementsHost _host;
    private readonly WebRealm _realm;
    private readonly JsObject _constructor;
    private bool _read;
    private JsValue _connected, _disconnected, _adopted, _attributeChanged, _formAssociated, _formReset, _formDisabled, _formStateRestore;
    private List<string> _observed = [];
    private CustomElementCallbacks _callbacks;
    private bool _disableInternals, _disableShadow, _isFormAssociated;
    private CustomElementConstructor? _delegate;

    public ScriptDefinition(CustomElementsHost host, WebRealm realm, string name, JsObject constructor, string? extends)
        : base(name, extends)
    {
        _host = host;
        _realm = realm;
        _constructor = constructor;
    }

    /// <summary>The class, as the value <c>customElements.get</c> and <c>whenDefined</c> return.</summary>
    public JsValue ClassValue => JsValue.FromObject(_constructor);

    public override object ConstructorIdentity => _constructor;

    public override IReadOnlyCollection<string> ObservedAttributes
    {
        get
        {
            EnsureRead();
            return _observed;
        }
    }

    public override CustomElementCallbacks Callbacks
    {
        get
        {
            EnsureRead();
            return _callbacks;
        }
    }

    public override bool DisableInternals
    {
        get
        {
            EnsureRead();
            return _disableInternals;
        }
    }

    public override bool DisableShadow
    {
        get
        {
            EnsureRead();
            return _disableShadow;
        }
    }

    public override bool FormAssociated
    {
        get
        {
            EnsureRead();
            return _isFormAssociated;
        }
    }

    /// <summary>The class as a <see cref="CustomElementConstructor"/> for C# callers: calling it constructs a new element through script.</summary>
    public CustomElementConstructor Constructor => _delegate ??= new ClassCallable(this).Invoke;

    // The delegate's target: constructs through script, and lets the bindings hand the class itself back to script.
    private sealed class ClassCallable(ScriptDefinition owner) : IScriptCallable
    {
        public WebRealm Realm => owner._realm;

        public JsObject ScriptObject => owner._constructor;

        public HTMLElement Invoke()
        {
            MutableNode node;
            using (owner._host.EnterReactions())
            {
                node = owner.Construct(owner._host.Document);
            }

            return owner._host.Bridge.GetElement(node);
        }
    }

    private JsRealm Js => _realm.Js;

    // HTML 4.13.4 define, steps 14 to 19, in order.
    private void EnsureRead()
    {
        if (_read)
        {
            return;
        }

        var prototypeValue = Js.Get(_constructor, "prototype");
        if (prototypeValue.AsObject is not { } prototype)
        {
            throw Js.NewException("TypeError", "The custom element constructor's prototype is not an object.");
        }

        _connected = Callback(prototype, "connectedCallback");
        _disconnected = Callback(prototype, "disconnectedCallback");
        // The move callback is read in its place (HTML 4.13.4 define, step 14.4); moveBefore() is not implemented yet, so it is never called.
        _ = Callback(prototype, "connectedMoveCallback");
        _adopted = Callback(prototype, "adoptedCallback");
        _attributeChanged = Callback(prototype, "attributeChangedCallback");
        var observed = new List<string>();
        if (!_attributeChanged.IsUndefined)
        {
            var value = Js.Get(_constructor, "observedAttributes");
            if (!value.IsUndefined)
            {
                observed = StringSequence(value, "observedAttributes");
            }
        }

        bool disableInternals = false, disableShadow = false;
        var disabled = Js.Get(_constructor, "disabledFeatures");
        if (!disabled.IsUndefined)
        {
            foreach (string feature in StringSequence(disabled, "disabledFeatures"))
            {
                disableInternals |= feature == "internals";
                disableShadow |= feature == "shadow";
            }
        }

        bool formAssociated = JsRealm.ToBoolean(Js.Get(_constructor, "formAssociated"));
        if (formAssociated)
        {
            _formAssociated = Callback(prototype, "formAssociatedCallback");
            _formReset = Callback(prototype, "formResetCallback");
            _formDisabled = Callback(prototype, "formDisabledCallback");
            _formStateRestore = Callback(prototype, "formStateRestoreCallback");
        }

        _observed = observed;
        _disableInternals = disableInternals;
        _disableShadow = disableShadow;
        _isFormAssociated = formAssociated;
        var flags = CustomElementCallbacks.None;
        flags |= _connected.IsUndefined ? 0 : CustomElementCallbacks.Connected;
        flags |= _disconnected.IsUndefined ? 0 : CustomElementCallbacks.Disconnected;
        flags |= _adopted.IsUndefined ? 0 : CustomElementCallbacks.Adopted;
        flags |= _attributeChanged.IsUndefined ? 0 : CustomElementCallbacks.AttributeChanged;
        flags |= _formAssociated.IsUndefined ? 0 : CustomElementCallbacks.FormAssociated;
        flags |= _formReset.IsUndefined ? 0 : CustomElementCallbacks.FormReset;
        flags |= _formDisabled.IsUndefined ? 0 : CustomElementCallbacks.FormDisabled;
        flags |= _formStateRestore.IsUndefined ? 0 : CustomElementCallbacks.FormStateRestore;
        _callbacks = flags;
        _read = true;
    }

    private JsValue Callback(JsObject prototype, string name)
    {
        var value = Js.Get(prototype, name);
        if (value.IsUndefined)
        {
            return value;
        }

        if (!JsRealm.IsCallable(value))
        {
            throw Js.NewException("TypeError", "The '" + name + "' property of the custom element's prototype is not a function.");
        }

        return value;
    }

    // Web IDL conversion of an ECMAScript value to sequence<DOMString>: through the iterable protocol.
    private List<string> StringSequence(JsValue value, string what)
    {
        if (value.AsObject is not { } obj)
        {
            throw Js.NewException("TypeError", "The custom element's '" + what + "' is not an iterable.");
        }

        var method = Js.Get(obj, Js.WellKnownSymbol("iterator"));
        if (!JsRealm.IsCallable(method))
        {
            throw Js.NewException("TypeError", "The custom element's '" + what + "' is not an iterable.");
        }

        var iterator = Js.Call(method, value);
        if (iterator.AsObject is not { } iteratorObject)
        {
            throw Js.NewException("TypeError", "The custom element's '" + what + "' iterator is not an object.");
        }

        var next = Js.Get(iteratorObject, "next");
        var result = new List<string>();
        while (true)
        {
            var step = Js.Call(next, iterator);
            if (step.AsObject is not { } stepObject)
            {
                throw Js.NewException("TypeError", "The custom element's '" + what + "' iterator returned a non-object.");
            }

            if (JsRealm.ToBoolean(Js.Get(stepObject, "done")))
            {
                return result;
            }

            var item = Js.Get(stepObject, "value");
            result.Add(item.IsString ? item.AsString : Js.ToDisplayString(item));
        }
    }

    /// <inheritdoc />
    public override MutableNode Construct(MutableDocument document)
    {
        var result = Js.Construct(JsValue.FromObject(_constructor));
        if (!WebRealm.TryUnwrap<Dom.Node>(result, out var node))
        {
            throw Js.NewException("TypeError", "The custom element constructor did not return an HTMLElement.");
        }

        return _host.Bridge.NodeOf(node);
    }

    private JsValue ElementValue(MutableNode element) => _realm.Wrap(_host.Bridge.GetElement(element));

    private void Invoke(JsValue callback, MutableNode element, params ReadOnlySpan<JsValue> args) =>
        Js.Call(callback, ElementValue(element), args);

    public override void Connected(MutableNode element) => Invoke(_connected, element);

    public override void Disconnected(MutableNode element) => Invoke(_disconnected, element);

    // DOM adopt step 4: the callback gets the old and the new document; the element and both documents are looked up in the document that
    // owns each (the element's object moved with it).
    public override void Adopted(MutableNode element, MutableDocument oldDocument, MutableDocument newDocument)
    {
        if (_adopted.IsUndefined || DomHost.For(newDocument) is not { } target)
        {
            return;
        }

        var oldHost = DomHost.For(oldDocument);
        Js.Call(
            _adopted,
            _realm.Wrap(target.Wrap(element)!),
            oldHost is null ? JsValue.Null : _realm.Wrap(oldHost.DocumentObject),
            _realm.Wrap(target.DocumentObject));
    }

    public override void AttributeChanged(MutableNode element, string localName, string? oldValue, string? newValue, AttributeNamespace ns) =>
        Invoke(
            _attributeChanged,
            element,
            JsValue.FromString(localName),
            Nullable(oldValue),
            Nullable(newValue),
            Nullable(ClrDefinition.NamespaceUri(ns)));

    public override void FormAssociatedCallback(MutableNode element, MutableNode form) =>
        Invoke(_formAssociated, element, form.IsNull ? JsValue.Null : _realm.Wrap(_host.Bridge.Wrap(form)));

    public override void FormReset(MutableNode element) => Invoke(_formReset, element);

    public override void FormDisabled(MutableNode element, bool disabled) => Invoke(_formDisabled, element, JsValue.FromBoolean(disabled));

    public override void FormStateRestore(MutableNode element, object? state, string mode) =>
        Invoke(_formStateRestore, element, Nullable(state as string), JsValue.FromString(mode));

    private static JsValue Nullable(string? s) => s is null ? JsValue.Null : JsValue.FromString(s);
}
