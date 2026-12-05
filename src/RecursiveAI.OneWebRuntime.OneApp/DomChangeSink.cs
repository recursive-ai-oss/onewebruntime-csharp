using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Proxies;
using Ui = OneUI.Components;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>
/// Applies the commits of a OneUI <see cref="Ui.UiContext"/> to a subtree of a web document: node ids become DOM nodes, changes become DOM
/// operations (DOM §4.4, §4.9, §4.10; CSSOM §6.7 for inline style) and the listeners the component asked for become event listeners that call
/// back into the context. It is what lets a OneUI component live inside a custom element's shadow tree.
/// </summary>
/// <remarks>Threading: the event-loop thread, which is also the thread of the <see cref="Ui.UiContext"/>.</remarks>
internal sealed class DomChangeSink : Ui.IChangeSink, Ui.IElementProxyHost, IDisposable
{
    private readonly Document _document;
    private readonly Node _root;
    private readonly Dictionary<int, Node> _nodes = [];
    private readonly Dictionary<(int Node, string Type), IDisposable> _listeners = [];
    private readonly HashSet<string> _sheets = [];
    private readonly Action<string>? _diagnostics;
    private Ui.UiContext? _context;

    /// <summary>Creates a sink whose node 1 is <paramref name="root"/> (the custom element's shadow root, or the element itself).</summary>
    /// <param name="document">The document the nodes are created in.</param>
    /// <param name="root">The container the components are mounted into.</param>
    /// <param name="diagnostics">Told about a change that cannot be applied without failing the commit.</param>
    public DomChangeSink(Document document, Node root, Action<string>? diagnostics = null)
    {
        _document = document;
        _root = root;
        _diagnostics = diagnostics;
        _nodes[Ui.ChangeSetProtocol.RootNode] = root;
    }

    /// <summary>The context the sink delivers events to; set once, right after the context is made.</summary>
    public Ui.UiContext Context
    {
        set => _context = value;
    }

    /// <summary>The DOM node a node id stands for, or null.</summary>
    /// <param name="id">The id from a change.</param>
    public Node? NodeOf(int id) => _nodes.GetValueOrDefault(id);

    /// <inheritdoc />
    public void Apply(Ui.ChangeSet changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        foreach (Ui.Change c in changes.Changes)
        {
            Apply(c);
        }
    }

    private Node Get(int id) => _nodes.TryGetValue(id, out Node? n) ? n : throw new Ui.ChangeSetException("The change names node " + id + ", which does not exist.");

    private Element GetElement(int id) => Get(id) as Element ?? throw new Ui.ChangeSetException("Node " + id + " is not an element.");

    private void Apply(Ui.Change c)
    {
        switch (c.Kind)
        {
            case Ui.ChangeKind.CreateElement:
                _nodes[c.Node] = _document.CreateElement(c.Name!, null);
                break;
            case Ui.ChangeKind.CreateElementNS:
                _nodes[c.Node] = _document.CreateElementNS(c.Value, c.Name!);
                break;
            case Ui.ChangeKind.CreateText:
                _nodes[c.Node] = _document.CreateTextNode(c.Value ?? "");
                break;
            case Ui.ChangeKind.Insert:
            case Ui.ChangeKind.Move:
                Get(c.Node).InsertBefore(Get(c.Other), c.Before == 0 ? null : Get(c.Before));
                break;
            case Ui.ChangeKind.Remove:
                {
                    Node node = Get(c.Node);
                    node.ParentNode?.RemoveChild(node);
                    Forget(node, c.Node);
                    break;
                }

            case Ui.ChangeKind.SetAttribute:
                GetElement(c.Node).SetAttribute(c.Name!, c.Value ?? "");
                break;
            case Ui.ChangeKind.RemoveAttribute:
                GetElement(c.Node).RemoveAttribute(c.Name!);
                break;
            case Ui.ChangeKind.SetText:
                Get(c.Node).NodeValue = c.Value ?? "";
                break;
            case Ui.ChangeKind.AddClass:
                GetElement(c.Node).ClassList.Add(c.Name!);
                break;
            case Ui.ChangeKind.RemoveClass:
                GetElement(c.Node).ClassList.Remove(c.Name!);
                break;
            case Ui.ChangeKind.SetStyle:
                ((HTMLElement)GetElement(c.Node)).Style.SetProperty(c.Name!, c.Value ?? "");
                break;
            case Ui.ChangeKind.RemoveStyle:
                ((HTMLElement)GetElement(c.Node)).Style.RemoveProperty(c.Name!);
                break;
            case Ui.ChangeKind.SetProperty:
                SetProperty(GetElement(c.Node), c);
                break;
            case Ui.ChangeKind.AddListener:
                AddListener(c.Node, GetElement(c.Node), c.Name!);
                break;
            case Ui.ChangeKind.RemoveListener:
                if (_listeners.Remove((c.Node, c.Name!), out IDisposable? subscription))
                {
                    subscription.Dispose();
                }

                break;
            case Ui.ChangeKind.AddStyleSheet:
                AddStyleSheet(c.Name!, c.Value ?? "");
                break;
            case Ui.ChangeKind.Focus:
                ((HTMLElement)GetElement(c.Node)).Focus();
                break;
            case Ui.ChangeKind.ScrollIntoView:
                _ = IgnoreScrollResult(GetElement(c.Node).ScrollIntoView(new ScrollIntoViewOptions
                {
                    Block = ParseAlignment(c.Name),
                    Inline = ParseAlignment(c.Value),
                    Behavior = c.Other == 2 ? ScrollBehavior.Smooth : c.Other == 1 ? ScrollBehavior.Instant : ScrollBehavior.Auto,
                }));
                break;
            case Ui.ChangeKind.ScrollTo:
                _ = IgnoreScrollResult(GetElement(c.Node).ScrollTo(new ScrollToOptions { Left = ParseNumber(c.Name), Top = ParseNumber(c.Value), Behavior = BehaviorOf(c.Other) }));
                break;
            case Ui.ChangeKind.ScrollBy:
                _ = IgnoreScrollResult(GetElement(c.Node).ScrollBy(new ScrollToOptions { Left = ParseNumber(c.Name) ?? 0, Top = ParseNumber(c.Value) ?? 0, Behavior = BehaviorOf(c.Other) }));
                break;
            default:
                throw new Ui.ChangeSetException("The change kind " + c.Kind + " is not part of the change-set protocol this adapter knows.");
        }
    }

    // Scrolling runs as a task of the loop; a failure there is not the commit's.
    private static async Task IgnoreScrollResult(Task<ScrollResult> scroll)
    {
        try
        {
            await scroll.ConfigureAwait(true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static ScrollBehavior BehaviorOf(int code) => code == 2 ? ScrollBehavior.Smooth : code == 1 ? ScrollBehavior.Instant : ScrollBehavior.Auto;

    private static double? ParseNumber(string? text) =>
        text is not null && double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;

    private static ScrollLogicalPosition ParseAlignment(string? text) => text switch
    {
        "center" => ScrollLogicalPosition.Center,
        "end" => ScrollLogicalPosition.End,
        "nearest" => ScrollLogicalPosition.Nearest,
        _ => ScrollLogicalPosition.Start,
    };

    // A removed node takes its whole subtree and its listeners with it; ids are never reused (change-set protocol).
    private void Forget(Node node, int id)
    {
        var stale = new List<int>();
        foreach (KeyValuePair<int, Node> pair in _nodes)
        {
            if (pair.Key != Ui.ChangeSetProtocol.RootNode && (ReferenceEquals(pair.Value, node) || node.Contains(pair.Value)))
            {
                stale.Add(pair.Key);
            }
        }

        foreach (int key in stale)
        {
            _nodes.Remove(key);
        }

        foreach ((int Node, string Type) key in new List<(int Node, string Type)>(_listeners.Keys))
        {
            if (!_nodes.ContainsKey(key.Node) && _listeners.Remove(key, out IDisposable? subscription))
            {
                subscription.Dispose();
            }
        }

        _ = id;
    }

    private static void SetProperty(Element element, Ui.Change c)
    {
        object? value = c.ValueKind switch
        {
            Ui.PropertyKind.Null => null,
            Ui.PropertyKind.Boolean => c.Number != 0,
            Ui.PropertyKind.Number => c.Number,
            _ => c.Value,
        };
        // HTML §3.2.7 reflecting: the property is the script-visible one, whichever interface the element has.
        JsBridge.Set(element, c.Name!, value);
    }

    private void AddStyleSheet(string key, string css)
    {
        if (!_sheets.Add(key))
        {
            return;
        }

        // A shadow tree's sheet is a style element in it (HTML §4.2.6); a component's rules reach only its own elements.
        Element style = _document.CreateElement("style", null);
        style.TextContent = css;
        _root.InsertBefore(style, _root.FirstChild);
    }

    private void AddListener(int id, Element element, string type)
    {
        if (_listeners.ContainsKey((id, type)))
        {
            return;
        }

        _listeners[(id, type)] = element.On(type, e => Deliver(id, element, e));
    }

    private void Deliver(int id, Element element, Event e)
    {
        if (_context is not { } context)
        {
            return;
        }

        int target = TargetId(e.Target as Node) is var t && t != 0 ? t : id;
        Ui.DomEvent ui = Convert(e, target);
        try
        {
            context.Dispatch(id, ui);
        }
        catch (Ui.ChangeSetException ex)
        {
            _diagnostics?.Invoke(ex.Message);
        }

        if (ui.PropagationStopped)
        {
            e.StopPropagation();
        }

        if (ui.DefaultPrevented)
        {
            e.PreventDefault();
        }

        _ = element;
    }

    private int TargetId(Node? node)
    {
        if (node is null)
        {
            return 0;
        }

        foreach (KeyValuePair<int, Node> pair in _nodes)
        {
            if (ReferenceEquals(pair.Value, node))
            {
                return pair.Key;
            }
        }

        return 0;
    }

    private static Ui.EventModifiers Modifiers(bool ctrl, bool shift, bool alt, bool meta)
    {
        Ui.EventModifiers m = Ui.EventModifiers.None;
        if (ctrl)
        {
            m |= Ui.EventModifiers.Control;
        }

        if (shift)
        {
            m |= Ui.EventModifiers.Shift;
        }

        if (alt)
        {
            m |= Ui.EventModifiers.Alt;
        }

        if (meta)
        {
            m |= Ui.EventModifiers.Meta;
        }

        return m;
    }

    // The payload class has to be the one OneUI expects for the event type (DomEvents.PayloadOf).
    private static Ui.DomEvent Convert(Event e, int target)
    {
        Type? payload = Ui.DomEvents.PayloadOf(e.Type);
        if (payload == typeof(Ui.MouseEvent) && e is MouseEvent mouse)
        {
            return new Ui.MouseEvent(e.Type)
            {
                Target = target,
                Button = mouse.Button,
                ClientX = mouse.ClientX,
                ClientY = mouse.ClientY,
                DeltaX = e is WheelEvent wheel ? wheel.DeltaX : 0,
                DeltaY = e is WheelEvent wheelY ? wheelY.DeltaY : 0,
                Modifiers = Modifiers(mouse.CtrlKey, mouse.ShiftKey, mouse.AltKey, mouse.MetaKey),
            };
        }

        if (payload == typeof(Ui.KeyboardEvent) && e is KeyboardEvent key)
        {
            return new Ui.KeyboardEvent(e.Type)
            {
                Target = target,
                Key = key.Key,
                Code = key.Code,
                Repeat = key.Repeat,
                Modifiers = Modifiers(key.CtrlKey, key.ShiftKey, key.AltKey, key.MetaKey),
            };
        }

        if (payload == typeof(Ui.InputEvent))
        {
            string value = e.Target is HTMLInputElement i ? i.Value : e.Target is HTMLTextAreaElement a ? a.Value : e.Target is HTMLSelectElement s ? s.Value : "";
            return new Ui.InputEvent(e.Type) { Target = target, Value = value, Checked = e.Target is HTMLInputElement c && c.Checked };
        }

        if (payload == typeof(Ui.FocusEvent))
        {
            return new Ui.FocusEvent(e.Type) { Target = target };
        }

        return new Ui.DomEvent(e.Type) { Target = target };
    }

    /// <inheritdoc />
    public object GetProxy(int node, string tag) => Get(node);

    /// <summary>Removes the listeners the components registered.</summary>
    public void Dispose()
    {
        foreach (IDisposable subscription in _listeners.Values)
        {
            subscription.Dispose();
        }

        _listeners.Clear();
        _nodes.Clear();
        _nodes[Ui.ChangeSetProtocol.RootNode] = _root;
    }
}
