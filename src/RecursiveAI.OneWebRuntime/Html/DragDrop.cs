using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Host;
using File = RecursiveAI.OneWebRuntime.Files.File;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class DragEvent
{
    private DataTransfer? _dataTransfer;

    private partial void Construct(string type, DragEventInit? eventInitDict)
    {
        CreateMouse(new H.DragEvent(), type, eventInitDict);
        _dataTransfer = eventInitDict?.DataTransfer;
    }

    /// <summary>Implements <c>dataTransfer</c> (HTML §6.11.4): the data of the drag, in the mode the event's type gives it.</summary>
    public virtual partial DataTransfer? DataTransfer => _dataTransfer;
}

/// <summary>
/// The drag-and-drop processing model (HTML §6.11.5): a drag starts when the primary button is pressed on a draggable element and moves, and
/// runs on the trusted mouse events that reach the window; files the host drops from outside enter through <see cref="DropFiles"/>.
/// </summary>
/// <remarks>
/// Known differences from a browser: the periodic <c>drag</c> and <c>dragover</c> events (every 350 ms ± 200 ms) are not repeated while the pointer
/// is still, the <c>pointercancel</c> that ends pointer events when a drag starts is not sent, and the <c>click</c> the renderer makes after the button
/// is released over the source is not suppressed.
/// </remarks>
internal sealed class DragDropController(DomHost host)
{
    /// <summary>The distance the pointer must move with the button down before a drag starts, in CSS pixels.</summary>
    internal const double StartDistance = 4;

    private Element? _candidate;
    private double _startX;
    private double _startY;

    private bool _dragging;
    private Element? _source;
    private DataTransfer? _data;
    private DragDataStore? _store;
    private Element? _over;
    private string _operation = "none";

    /// <summary>Whether a drag started by the pointer is in progress.</summary>
    public bool IsDragging => _dragging;

    private Window? View => host.DefaultView;

    // ---- pointer driven drags ----

    public void MouseDown(Element? target, double x, double y, int button)
    {
        if (_dragging)
        {
            return;
        }

        _candidate = button == 0 ? DraggableAncestor(target) : null;
        _startX = x;
        _startY = y;
    }

    public void MouseMove(double x, double y, int buttons)
    {
        if (_dragging)
        {
            Update(x, y);
            return;
        }

        if (_candidate is null)
        {
            return;
        }

        if ((buttons & 1) == 0)
        {
            _candidate = null;
            return;
        }

        if (Math.Abs(x - _startX) < StartDistance && Math.Abs(y - _startY) < StartDistance)
        {
            return;
        }

        Start(_candidate, x, y);
        _candidate = null;
    }

    public void MouseUp(double x, double y)
    {
        _candidate = null;
        if (_dragging)
        {
            Update(x, y);
            End(drop: true, x, y);
        }
    }

    public void KeyDown(string key)
    {
        // HTML §6.11.5: "if the user ends the drag-and-drop operation without dropping" (the Escape key).
        if (_dragging && key == "Escape")
        {
            End(drop: false, _startX, _startY);
        }
    }

    private static Element? DraggableAncestor(Element? target)
    {
        for (Element? e = target; e is not null; e = e.ParentElement)
        {
            // A press on a control the pointer edits or operates (text entry, a list box, editable content) selects or picks; it does not drag.
            if (TakesThePointerForEditing(e))
            {
                return null;
            }

            if (e is HTMLElement { Draggable: true })
            {
                return e;
            }
        }

        return null;
    }

    private static bool TakesThePointerForEditing(Element e) => e switch
    {
        HTMLInputElement input => input.Type is not ("button" or "submit" or "reset" or "image" or "checkbox" or "radio" or "range" or "color" or "file" or "hidden"),
        HTMLTextAreaElement or HTMLSelectElement => true,
        HTMLElement { IsContentEditable: true } => true,
        _ => false,
    };

    // HTML §6.11.5 step 1 of "drag-and-drop processing model": fire dragstart at the source node with a read/write store; when it is canceled
    // there is no drag.
    private void Start(Element source, double x, double y)
    {
        var store = new DragDataStore { Mode = DataStoreMode.ReadWrite, EffectAllowed = "uninitialized", DropEffect = "none" };
        // The data a link or an image brings with it (HTML §6.11.? "drag data store" defaults): its URL.
        string? url = source switch
        {
            HTMLAnchorElement a when a.HasAttribute("href") => a.Href,
            HTMLImageElement i => i.CurrentSrc is { Length: > 0 } c ? c : i.Src,
            _ => null,
        };
        if (!string.IsNullOrEmpty(url))
        {
            store.Items.Add(new DataItem { IsFile = false, Type = "text/uri-list", Text = url });
            store.Items.Add(new DataItem { IsFile = false, Type = "text/plain", Text = url });
        }

        var data = new DataTransfer(host.Scripting, store);
        if (!Send("dragstart", source, x, y, null, data, store, DataStoreMode.ReadWrite, cancelable: true))
        {
            return;
        }

        _store = store;
        _data = data;
        _source = source;
        _dragging = true;
        _over = null;
        _operation = "none";
        _startX = x;
        _startY = y;
        Update(x, y);
    }

    // The steps of the processing model that repeat while the drag goes on: drag at the source, then dragenter, dragleave and dragover at the
    // element under the pointer.
    private void Update(double x, double y)
    {
        DragDataStore store = _store!;
        Send("drag", _source!, x, y, null, _data!, store, DataStoreMode.Protected, cancelable: true);
        Element? target = host.DocumentObject.ElementFromPoint(x, y);
        if (!ReferenceEquals(target, _over))
        {
            Element? previous = _over;
            if (target is not null)
            {
                InitialDropEffect(store);
                Send("dragenter", target, x, y, previous, _data!, store, DataStoreMode.Protected, cancelable: true);
            }

            if (previous is not null)
            {
                Send("dragleave", previous, x, y, target, _data!, store, DataStoreMode.Protected, cancelable: false);
            }

            _over = target;
        }

        _operation = "none";
        if (target is not null)
        {
            InitialDropEffect(store);
            bool accepted = !Send("dragover", target, x, y, null, _data!, store, DataStoreMode.Protected, cancelable: true);
            _operation = accepted && Permits(store.EffectAllowed, store.DropEffect) ? store.DropEffect : "none";
        }
    }

    // HTML "drag-and-drop processing model", the end of an operation: drop at the current target when the operation is not none, dragleave
    // otherwise, then dragend at the source with the operation as dropEffect.
    private void End(bool drop, double x, double y)
    {
        DragDataStore store = _store!;
        Element? target = _over;
        string operation = drop ? _operation : "none";
        if (target is not null && operation != "none")
        {
            store.DropEffect = operation;
            if (Send("drop", target, x, y, null, _data!, store, DataStoreMode.ReadOnly, cancelable: true))
            {
                // Not canceled: the drop was not accepted.
                operation = "none";
            }
            else
            {
                operation = store.DropEffect is "copy" or "link" or "move" ? store.DropEffect : operation;
            }
        }
        else
        {
            if (target is not null)
            {
                Send("dragleave", target, x, y, null, _data!, store, DataStoreMode.Protected, cancelable: false);
            }

            operation = "none";
        }

        store.DropEffect = operation;
        Element source = _source!;
        DataTransfer data = _data!;
        _dragging = false;
        _source = null;
        _over = null;
        Send("dragend", source, x, y, null, data, store, DataStoreMode.Protected, cancelable: false);
        store.Mode = DataStoreMode.Disabled;
        _store = null;
        _data = null;
    }

    // ---- files and text dropped from outside ----

    /// <summary>
    /// A drag of files from outside the page ends over it: dragenter and dragover at the element under the point and, when dragover was canceled,
    /// drop; otherwise dragleave. Returns whether the page accepted the drop.
    /// </summary>
    public bool DropFiles(double x, double y, IReadOnlyList<HostDroppedFile> files)
    {
        var store = new DragDataStore { Mode = DataStoreMode.Protected, EffectAllowed = "all", DropEffect = "none" };
        foreach (HostDroppedFile f in files)
        {
            var file = new File(new Files.BlobBytes(f.Data.ToArray(), 0, f.Data.Length), f.Name, f.MimeType, f.LastModified.ToUnixTimeMilliseconds());
            store.Items.Add(new DataItem { IsFile = true, Type = f.MimeType.ToLowerInvariant(), FileData = file });
        }

        return Drop(x, y, store);
    }

    /// <summary>The same for string items: text and links.</summary>
    public bool DropStrings(double x, double y, IReadOnlyList<HostDroppedString> items)
    {
        var store = new DragDataStore { Mode = DataStoreMode.Protected, EffectAllowed = "all", DropEffect = "none" };
        foreach (HostDroppedString item in items)
        {
            string type = item.Type.ToLowerInvariant();
            if (!store.Items.Any(i => i.Type == type))
            {
                store.Items.Add(new DataItem { IsFile = false, Type = type, Text = item.Data });
            }
        }

        return Drop(x, y, store);
    }

    private bool Drop(double x, double y, DragDataStore store)
    {
        var data = new DataTransfer(host.Scripting, store);
        Element? target = host.DocumentObject.ElementFromPoint(x, y);
        bool accepted = false;
        if (target is not null)
        {
            InitialDropEffect(store);
            Send("dragenter", target, x, y, null, data, store, DataStoreMode.Protected, cancelable: true);
            InitialDropEffect(store);
            bool over = !Send("dragover", target, x, y, null, data, store, DataStoreMode.Protected, cancelable: true);
            // HTML "drag-and-drop processing model": a text control or editable element takes text without the page asking for it.
            bool editable = !over && TakesText(target) && store.Items.Any(i => !i.IsFile && i.Type == "text/plain");
            if (editable)
            {
                InitialDropEffect(store);
            }

            if (editable || (over && Permits(store.EffectAllowed, store.DropEffect) && store.DropEffect != "none"))
            {
                accepted = !Send("drop", target, x, y, null, data, store, DataStoreMode.ReadOnly, cancelable: true);
            }
            else
            {
                Send("dragleave", target, x, y, null, data, store, DataStoreMode.Protected, cancelable: false);
            }
        }

        store.Mode = DataStoreMode.Disabled;
        return accepted;
    }

    private static bool TakesText(Element e) => e switch
    {
        HTMLInputElement input => input.Type is "text" or "search" or "url" or "tel" or "email" or "password" && !input.ReadOnly && !input.Disabled,
        HTMLTextAreaElement area => !area.ReadOnly && !area.Disabled,
        HTMLElement { IsContentEditable: true } => true,
        _ => false,
    };

    // ---- events ----

    // HTML §6.11.5 (drag events): the initial dropEffect of dragenter and dragover comes from effectAllowed.
    private static void InitialDropEffect(DragDataStore store) => store.DropEffect = store.EffectAllowed switch
    {
        "uninitialized" or "copy" or "copyLink" or "copyMove" or "all" => "copy",
        "link" or "linkMove" => "link",
        "move" => "move",
        _ => "none",
    };

    // Whether the effect the target chose is one the source allows.
    private static bool Permits(string allowed, string effect) => effect switch
    {
        "copy" => allowed is "uninitialized" or "all" or "copy" or "copyLink" or "copyMove",
        "link" => allowed is "uninitialized" or "all" or "link" or "copyLink" or "linkMove",
        "move" => allowed is "uninitialized" or "all" or "move" or "copyMove" or "linkMove",
        _ => false,
    };

    // Sends one drag event and returns whether it was NOT canceled (the dispatch result), with the store in the mode the event type needs.
    private bool Send(string type, Element target, double x, double y, Element? related, DataTransfer data, DragDataStore store, DataStoreMode mode, bool cancelable)
    {
        store.Mode = mode;
        var e = new DragEvent(type, new DragEventInit
        {
            Bubbles = true,
            Cancelable = cancelable,
            Composed = true,
            View = View,
            ClientX = x,
            ClientY = y,
            ScreenX = x,
            ScreenY = y,
            RelatedTarget = related,
            DataTransfer = data,
        });
        return Html.Fire.Dispatch(target, e);
    }
}
