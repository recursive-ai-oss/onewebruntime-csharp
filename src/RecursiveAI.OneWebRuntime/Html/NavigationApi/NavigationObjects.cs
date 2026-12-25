using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>A <c>NavigateEvent</c>'s interception state (HTML).</summary>
internal enum InterceptionState
{
    None,
    Intercepted,
    Committed,
    Scrolled,
    Finished,
}

public partial class NavigateEvent
{
    private Navigation? _owner;
    private NavigationType _navigationType;
    private NavigationDestination _destination = null!;
    private bool _canIntercept;
    private bool _userInitiated;
    private bool _hashChange;
    private AbortSignal _signal = null!;
    private Fetch.FormData? _formData;
    private string? _downloadRequest;
    private object? _info;
    private bool _hasUAVisualTransition;
    private Element? _sourceElement;

    internal NavigateEvent(Navigation owner, NavigateInfo info, NavigationDestination destination, AbortController controller, object? script, bool hashChange, bool canIntercept)
        : this()
    {
        _info = script;
        _hashChange = hashChange;
        _canIntercept = canIntercept;
        _owner = owner;
        _navigationType = info.Type;
        _destination = destination;
        _userInitiated = info.UserInitiated;
        _sourceElement = info.SourceElement;
        _formData = info.FormData;
        _downloadRequest = info.DownloadRequest;
        _signal = controller.Signal;
        Controller = controller;
        Url = info.Url;
        ClassicState = info.ClassicState;
        TraverseAction = info.Traverse;
    }

    private partial void Construct(string type, NavigateEventInit eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict.Bubbles, eventInitDict.Cancelable, eventInitDict.Composed);
        Inner.HostData = this;
        _navigationType = eventInitDict.NavigationType;
        _destination = eventInitDict.Destination;
        _canIntercept = eventInitDict.CanIntercept;
        _userInitiated = eventInitDict.UserInitiated;
        _hashChange = eventInitDict.HashChange;
        _signal = eventInitDict.Signal;
        _formData = eventInitDict.FormData;
        _downloadRequest = eventInitDict.DownloadRequest;
        _info = eventInitDict.Info;
        _hasUAVisualTransition = eventInitDict.HasUAVisualTransition;
        _sourceElement = eventInitDict.SourceElement;
    }

    internal void Initialize(string type, bool cancelable)
    {
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, false, cancelable, false);
        Inner.HostData = this;
        Inner.IsTrusted = true;
    }

    public virtual partial NavigationType NavigationType => _navigationType;

    public virtual partial NavigationDestination Destination => _destination;

    public virtual partial bool CanIntercept => _canIntercept;

    public virtual partial bool UserInitiated => _userInitiated;

    public virtual partial bool HashChange => _hashChange;

    public virtual partial AbortSignal Signal => _signal;

    public virtual partial Fetch.FormData? FormData => _formData;

    public virtual partial string? DownloadRequest => _downloadRequest;

    public virtual partial object? Info => _info ?? UndefinedValue.Instance;

    public virtual partial bool HasUAVisualTransition => _hasUAVisualTransition;

    public virtual partial Element? SourceElement => _sourceElement;

    internal AbortController? Controller { get; }

    internal UrlRecord Url { get; private set; } = null!;

    internal SerializedValue? ClassicState { get; }

    internal Action? TraverseAction { get; }

    internal bool Dispatching { get; set; }

    internal InterceptionState State { get; set; }

    internal List<NavigationPrecommitHandler> PrecommitHandlers { get; } = [];

    internal List<NavigationInterceptHandler> Handlers { get; } = [];

    internal NavigationFocusReset? FocusReset { get; private set; }

    internal NavigationScrollBehavior? ScrollBehavior { get; private set; }

    internal Element? FocusedAtStart { get; set; }

    // HTML "perform shared checks".
    private Navigation Checked()
    {
        if (_owner is { FullyActive: false })
        {
            throw WebErrors.Dom("The document is not fully active.", "InvalidStateError");
        }

        if (_owner is null || !IsTrusted)
        {
            throw WebErrors.Dom("Only a navigate event the browser fired can be intercepted.", "SecurityError");
        }

        if (DefaultPrevented)
        {
            throw WebErrors.Dom("The navigation was canceled.", "InvalidStateError");
        }

        return _owner;
    }

    public virtual partial void Intercept(NavigationInterceptOptions? options)
    {
        Checked();
        if (!_canIntercept)
        {
            throw WebErrors.Dom("This navigation cannot be intercepted.", "SecurityError");
        }

        if (!Dispatching)
        {
            throw WebErrors.Dom("intercept() is only for the event's listeners.", "InvalidStateError");
        }

        if (options?.PrecommitHandler is { } precommit)
        {
            if (!Cancelable)
            {
                throw WebErrors.Dom("A navigation that cannot be canceled takes no precommit handler.", "InvalidStateError");
            }

            PrecommitHandlers.Add(precommit);
        }

        State = InterceptionState.Intercepted;
        if (options?.Handler is { } handler)
        {
            Handlers.Add(handler);
        }

        FocusReset = options?.FocusReset ?? FocusReset;
        ScrollBehavior = options?.Scroll ?? ScrollBehavior;
    }

    public virtual partial void Scroll()
    {
        Navigation owner = Checked();
        if (State != InterceptionState.Committed)
        {
            throw WebErrors.Dom("scroll() is for the time between the commit and the end of the navigation.", "InvalidStateError");
        }

        owner.ProcessScroll(this);
    }

    // NavigationPrecommitController.redirect().
    internal void Redirect(string url, NavigationNavigateOptions? options)
    {
        Navigation owner = Checked();
        if (State != InterceptionState.Intercepted || _navigationType is not (NavigationType.Push or NavigationType.Replace))
        {
            throw WebErrors.Dom("Only a push or replace that is not committed yet can be redirected.", "InvalidStateError");
        }

        UrlRecord parsed = UrlParser.Parse(url, Url, null) ?? throw WebErrors.Dom("The URL '" + url + "' is not valid.", "SyntaxError");
        if (!owner.CanRewrite(parsed))
        {
            throw WebErrors.Dom("The document's URL cannot be rewritten to '" + url + "'.", "SecurityError");
        }

        if (options?.State is { } state)
        {
            owner.SetState(_destination, state);
        }

        if (options?.History is NavigationHistoryBehavior.Push)
        {
            _navigationType = NavigationType.Push;
        }
        else if (options?.History is NavigationHistoryBehavior.Replace)
        {
            _navigationType = NavigationType.Replace;
        }

        Url = parsed;
        _destination.Address = parsed.Serialize();
        _info = options?.Info ?? _info;
    }

    internal void AddHandler(NavigationInterceptHandler handler)
    {
        Checked();
        if (State != InterceptionState.Intercepted)
        {
            throw WebErrors.Dom("The navigation was already committed.", "InvalidStateError");
        }

        Handlers.Add(handler);
    }
}

public partial class NavigationPrecommitController
{
    private readonly NavigateEvent? _event;

    internal NavigationPrecommitController(NavigateEvent e)
        : this() => _event = e;

    public virtual partial void Redirect(string url, NavigationNavigateOptions? options)
    {
        ArgumentNullException.ThrowIfNull(url);
        _event!.Redirect(url, options);
    }

    public virtual partial void AddHandler(NavigationInterceptHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _event!.AddHandler(handler);
    }
}

public partial class NavigationDestination
{
    private readonly Navigation? _owner;
    private readonly NavigationHistoryEntry? _entry;
    private readonly bool _sameDocument;

    internal NavigationDestination(Navigation owner, string url, NavigationHistoryEntry? entry, SerializedValue? state, bool sameDocument)
        : this()
    {
        _owner = owner;
        Address = url;
        _entry = entry;
        SerializedState = state;
        _sameDocument = sameDocument;
    }

    internal string Address { get; set; } = "";

    internal SerializedValue? SerializedState { get; set; }

    public virtual partial string Url => Address;

    public virtual partial string Key => _entry?.Key ?? "";

    public virtual partial string Id => _entry?.Id ?? "";

    public virtual partial long Index => _entry?.Index ?? -1;

    public virtual partial bool SameDocument => _sameDocument;

    public virtual partial object? GetState() => _owner is null ? UndefinedValue.Instance : _owner.Deserialize(SerializedState);
}

public partial class NavigationHistoryEntry
{
    private readonly Navigation? _owner;

    internal NavigationHistoryEntry(Navigation owner, SessionHistoryEntry entry)
        : this()
    {
        _owner = owner;
        Entry = entry;
    }

    internal SessionHistoryEntry Entry { get; set; } = null!;

    private bool Active => _owner!.FullyActive;

    public virtual partial string? Url =>
        !Active ? "" : Entry.DocumentId != _owner!.DocumentId && Entry.HidesUrl ? null : Entry.Url.Serialize();

    public virtual partial string Key => Active ? Entry.Key : "";

    public virtual partial string Id => Active ? Entry.Id : "";

    public virtual partial long Index => Active ? _owner!.IndexOf(this) : -1;

    public virtual partial bool SameDocument => Active && Entry.DocumentId == _owner!.DocumentId;

    public virtual partial object? GetState() => Active ? _owner!.Deserialize(Entry.NavigationState) : UndefinedValue.Instance;
}

public partial class NavigationTransition
{
    private readonly NavigationType _type;
    private readonly NavigationHistoryEntry _from = null!;
    private readonly NavigationDestination _to = null!;

    internal NavigationTransition(NavigationType type, NavigationHistoryEntry from, NavigationDestination to)
        : this()
    {
        _type = type;
        _from = from;
        _to = to;
    }

    internal TaskCompletionSource CommittedSource { get; } = new(ImmediatePromiseState.Instance);

    internal TaskCompletionSource FinishedSource { get; } = new(ImmediatePromiseState.Instance);

    public virtual partial NavigationType NavigationType => _type;

    public virtual partial NavigationHistoryEntry From => _from;

    public virtual partial NavigationDestination To => _to;

    public virtual partial Task Committed => CommittedSource.Task;

    public virtual partial Task Finished => FinishedSource.Task;
}

public partial class NavigationActivation
{
    private NavigationHistoryEntry? _from;
    private NavigationHistoryEntry _entry = null!;
    private NavigationType _type;

    internal NavigationActivation(NavigationHistoryEntry? from, NavigationHistoryEntry entry, NavigationType type)
        : this()
    {
        _from = from;
        _entry = entry;
        _type = type;
    }

    // The same object tells of the latest activation, as for a document shown again.
    internal void Update(NavigationHistoryEntry? from, NavigationHistoryEntry entry, NavigationType type) => (_from, _entry, _type) = (from, entry, type);

    public virtual partial NavigationHistoryEntry? From => _from;

    public virtual partial NavigationHistoryEntry Entry => _entry;

    public virtual partial NavigationType NavigationType => _type;
}

public partial class NavigationCurrentEntryChangeEvent
{
    private NavigationType? _navigationType;
    private NavigationHistoryEntry _from = null!;

    internal NavigationCurrentEntryChangeEvent(NavigationType? type, NavigationHistoryEntry from)
        : this()
    {
        Inner = new RecursiveAI.OneHtml.Events.DomEvent("currententrychange", false, false, false);
        Inner.HostData = this;
        Inner.IsTrusted = true;
        _navigationType = type;
        _from = from;
    }

    private partial void Construct(string type, NavigationCurrentEntryChangeEventInit eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(eventInitDict);
        Inner = new RecursiveAI.OneHtml.Events.DomEvent(type, eventInitDict.Bubbles, eventInitDict.Cancelable, eventInitDict.Composed);
        Inner.HostData = this;
        _navigationType = eventInitDict.NavigationType;
        _from = eventInitDict.From;
    }

    public virtual partial NavigationType? NavigationType => _navigationType;

    public virtual partial NavigationHistoryEntry From => _from;
}
