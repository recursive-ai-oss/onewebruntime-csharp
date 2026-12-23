using System;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Firing events from the platform's own steps (HTML "fire an event"): the events are trusted and dispatched synchronously.</summary>
internal static class Fire
{
    /// <summary>Fires an event of the base <c>Event</c> interface at <paramref name="target"/>; returns false when it was canceled.</summary>
    public static bool Simple(EventTarget target, string type, bool bubbles = false, bool cancelable = false, bool composed = false) =>
        Dispatch(target, new Event(type, new EventInit { Bubbles = bubbles, Cancelable = cancelable, Composed = composed }));

    /// <summary>Dispatches a prepared event as a trusted one; returns the dispatch result (false when canceled).</summary>
    public static bool Dispatch(EventTarget target, Event e)
    {
        e.Inner.IsTrusted = true;
        if (target is HTMLMediaElement media)
        {
            e.FromPlatform = true;
            media.MediaHostIfAny?.Notify(media);
        }

        return target.DispatchEvent(e);
    }
}

public partial class ToggleEvent
{
    private string _oldState = string.Empty;
    private string _newState = string.Empty;
    private Element? _source;

    private partial void Construct(string type, ToggleEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _oldState = eventInitDict?.OldState ?? string.Empty;
        _newState = eventInitDict?.NewState ?? string.Empty;
        _source = eventInitDict?.Source;
    }

    /// <summary>Implements <c>oldState</c>.</summary>
    public virtual partial string OldState => _oldState;

    /// <summary>Implements <c>newState</c>.</summary>
    public virtual partial string NewState => _newState;

    /// <summary>Implements <c>source</c>.</summary>
    public virtual partial Element? Source => _source;
}

public partial class SubmitEvent
{
    private HTMLElement? _submitter;

    private partial void Construct(string type, SubmitEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _submitter = eventInitDict?.Submitter;
    }

    /// <summary>Implements <c>submitter</c>.</summary>
    public virtual partial HTMLElement? Submitter => _submitter;
}

public partial class FormDataEvent
{
    private partial void Construct(string type, FormDataEventInit eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict.Bubbles, eventInitDict.Cancelable, eventInitDict.Composed);
        Inner.HostData = this;
        _formData = eventInitDict.FormData;
    }

    private Fetch.FormData _formData = null!;

    /// <summary>Implements <c>formData</c>: the live entry list; edits made by a listener change what is submitted.</summary>
    public virtual partial Fetch.FormData FormData => _formData;
}

public partial class CommandEvent
{
    private string _command = string.Empty;
    private Element? _source;

    private partial void Construct(string type, CommandEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _command = eventInitDict?.Command ?? string.Empty;
        _source = eventInitDict?.Source;
    }

    /// <summary>Implements <c>source</c>.</summary>
    public virtual partial Element? Source => _source;

    /// <summary>Implements <c>command</c>.</summary>
    public virtual partial string Command => _command;
}
