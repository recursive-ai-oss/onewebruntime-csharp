using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Ui = OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>What <see cref="OneAppWebRuntime.Define{T}(string, Func{T}, Action{OneUiElementOptions{T}}?)"/> records for one tag.</summary>
internal sealed class OneUiDefinition
{
    public required string Tag { get; init; }

    public required Func<Ui.Component> Create { get; init; }

    public bool ShadowDom { get; init; } = true;

    /// <summary>Attribute (lower case) to the setter that hands its value to the component.</summary>
    public required IReadOnlyDictionary<string, Action<Ui.Component, string?>> Params { get; init; }
}

/// <summary>
/// How a OneUI component is shown as a custom element: attributes that become component parameters, and whether the component renders into
/// a shadow tree.
/// </summary>
/// <typeparam name="T">The component type.</typeparam>
public sealed class OneUiElementOptions<T>
    where T : Ui.Component
{
    private readonly Dictionary<string, Action<Ui.Component, string?>> _params = new(StringComparer.Ordinal);

    /// <summary>Whether the component renders into an open shadow root (the default), so its scoped styles cannot leak out and page styles cannot leak in; false renders into the element's light DOM.</summary>
    public bool ShadowDom { get; set; } = true;

    internal IReadOnlyDictionary<string, Action<Ui.Component, string?>> Params => _params;

    /// <summary>
    /// Maps an attribute to a component setter (HTML §4.13.3 observed attributes). The setter runs when the element connects, for an attribute
    /// that is present, and after every change of the attribute; a removed attribute passes <see langword="null"/>.
    /// </summary>
    /// <param name="attribute">The attribute's local name; compared in lower case.</param>
    /// <param name="set">Sets the parameter on the component. Runs on the event-loop thread inside one batch.</param>
    /// <returns>This object.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public OneUiElementOptions<T> Param(string attribute, Action<T, string?> set)
    {
        ArgumentNullException.ThrowIfNull(attribute);
        ArgumentNullException.ThrowIfNull(set);
        _params[attribute.ToLowerInvariant()] = (c, v) => set((T)c, v);
        return this;
    }

    /// <summary>A string attribute; a removed attribute passes the empty string.</summary>
    /// <param name="attribute">The attribute's local name.</param>
    /// <param name="set">Sets the parameter.</param>
    /// <returns>This object.</returns>
    public OneUiElementOptions<T> StringParam(string attribute, Action<T, string> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Param(attribute, (c, v) => set(c, v ?? ""));
    }

    /// <summary>A boolean attribute (HTML §2.3.2): present is true, removed is false.</summary>
    /// <param name="attribute">The attribute's local name.</param>
    /// <param name="set">Sets the parameter.</param>
    /// <returns>This object.</returns>
    public OneUiElementOptions<T> BoolParam(string attribute, Action<T, bool> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Param(attribute, (c, v) => set(c, v is not null));
    }

    /// <summary>An integer attribute (HTML §2.3.4.2 rules for parsing integers); a removed or invalid attribute passes 0.</summary>
    /// <param name="attribute">The attribute's local name.</param>
    /// <param name="set">Sets the parameter.</param>
    /// <returns>This object.</returns>
    public OneUiElementOptions<T> Int32Param(string attribute, Action<T, int> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Param(attribute, (c, v) => set(c, int.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int i) ? i : 0));
    }

    /// <summary>A floating-point attribute; a removed or invalid attribute passes 0.</summary>
    /// <param name="attribute">The attribute's local name.</param>
    /// <param name="set">Sets the parameter.</param>
    /// <returns>This object.</returns>
    public OneUiElementOptions<T> DoubleParam(string attribute, Action<T, double> set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return Param(attribute, (c, v) => set(c, double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0));
    }
}

/// <summary>
/// A OneUI component shown as an autonomous custom element (HTML §4.13). When the element connects, a fresh component is made from the
/// registry's factory and mounted into the element's shadow tree (or its light DOM); when it disconnects for good the component is
/// unmounted and its nodes go. The element is an ordinary <see cref="HTMLElement"/> to script and to C#.
/// </summary>
/// <remarks>Threading: the event-loop thread. A moved element (disconnected and connected again within one task) keeps its component and its state.</remarks>
public sealed class OneUiElement : CustomElement
{
    private readonly OneAppWebRuntime _runtime;
    private readonly OneUiDefinition _definition;
    private Ui.Component? _component;
    private Ui.UiContext? _context;
    private DomChangeSink? _sink;

    internal OneUiElement(OneAppWebRuntime runtime, OneUiDefinition definition)
    {
        _runtime = runtime;
        _definition = definition;
    }

    /// <summary>The component while the element is connected; null before it first connects and after it is unmounted.</summary>
    public Ui.Component? Component => _component;

    /// <summary>The component context the component is mounted in; null when there is no component.</summary>
    public new Ui.UiContext? Context => _context;

    /// <summary>The attributes this element class observes, in lower case.</summary>
    internal IEnumerable<string> ObservedAttributes => _definition.Params.Keys;

    /// <summary>Dispatches a bubbling, composed <c>CustomEvent</c> from the element (DOM §2.10), the way a component reports something to script.</summary>
    /// <param name="type">The event type.</param>
    /// <param name="detail">The event's <c>detail</c>; null for none.</param>
    /// <returns>False when a listener cancelled the event.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is null.</exception>
    public bool Emit(string type, object? detail = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        return DispatchEvent(new CustomEvent(type, new CustomEventInit { Bubbles = true, Composed = true, Detail = detail }));
    }

    /// <inheritdoc />
    protected override void OnConnected()
    {
        if (_component is not null)
        {
            return;
        }

        Document document = OwnerDocument!;
        Node root = _definition.ShadowDom ? ShadowRoot ?? AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }) : this;
        Ui.Component component = _definition.Create();
        var sink = new DomChangeSink(document, root, _runtime.Diagnostics);
        var context = new Ui.UiContext(sink) { ElementProxies = sink, Scheduler = new WindowScheduler(document.DefaultView!), Diagnostics = _runtime.Diagnostics };
        sink.Context = context;
        _sink = sink;
        _context = context;
        _component = component;
        context.Batch(() =>
        {
            foreach (KeyValuePair<string, Action<Ui.Component, string?>> p in _definition.Params)
            {
                if (GetAttribute(p.Key) is { } value)
                {
                    p.Value(component, value);
                }
            }

            context.Mount(component);
        });
    }

    /// <inheritdoc />
    protected override void OnDisconnected()
    {
        // HTML §4.13.6: moving an element disconnects and connects it in one task; wait for the end of the task before dropping its state.
        OwnerDocument?.DefaultView?.QueueMicrotask(() =>
        {
            if (!IsConnected)
            {
                Unmount();
            }
        });
    }

    /// <inheritdoc />
    protected override void OnAttributeChanged(string name, string? oldValue, string? newValue, string? namespaceUri)
    {
        if (_component is { } component && _context is { } context && _definition.Params.TryGetValue(name.ToLowerInvariant(), out Action<Ui.Component, string?>? set))
        {
            context.Batch(() => set(component, newValue));
        }
    }

    private void Unmount()
    {
        if (_component is null || _context is null)
        {
            return;
        }

        _context.Unmount(_component);
        _sink?.Dispose();
        _component = null;
        _context = null;
        _sink = null;
    }

    private sealed class WindowScheduler(Window window) : Ui.IUiScheduler
    {
        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            int id = window.SetTimeout(callback, (int)Math.Clamp(delay.TotalMilliseconds, 0, int.MaxValue));
            return new Handle(window, id);
        }

        private sealed class Handle(Window window, int id) : IDisposable
        {
            public void Dispose() => window.ClearTimeout(id);
        }
    }
}
