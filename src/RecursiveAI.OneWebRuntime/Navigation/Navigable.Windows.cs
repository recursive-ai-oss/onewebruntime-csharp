using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Navigation;

// Windows that know of each other: target names, openers, new windows and closing (HTML §7.3).
public sealed partial class Navigable
{
    // How far a chain of openers is followed to find a familiar window.
    private const int MaxOpenerDepth = 20;

    private sealed class OpenedCount
    {
        internal int Open;
    }

    // Shared by a window and everything opened from it, noopener or not: what the limit counts.
    private OpenedCount _opened = new();

    // On a top-level window, the windows that can reach each other (its popups and openers): a target name finds them, and their documents of
    // one origin share a script engine. A noopener window starts its own. Frames use the top's.
    private List<Navigable> _group = null!;

    private Navigable? _opener;

    // On a window: it has opened another window with an opener, from itself or a frame, or was opened that way. A script may still hold the
    // WindowProxy after the other window has closed or let go of its opener, so this is never cleared.
    private bool _related;
    private bool _openedByScript;

    internal bool IsOpenedByScript => _openedByScript;

    // HTML "is popup": window.open's features asked for a popup.
    internal bool IsPopup { get; private set; }
    private bool _closed;

    // The sandboxing a popup takes from the frame that opened it.
    private SandboxFlags _openedSandbox;

    /// <summary>The browsing context name, which link and form targets and <c>window.open</c> find it by; a frame's is at first its element's <c>name</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The window or frame that opened this one, or null: it was not opened by a page, was opened with <c>noopener</c>, or the opener is gone.
    /// </summary>
    public Navigable? Opener => _opener is { IsClosed: false } opener ? opener : null;

    // window.opener = null.
    internal void Disown() => _opener = null;

    /// <summary>True once the window was closed, by <see cref="Close"/> or by script, or the frame removed; it cannot navigate any more.</summary>
    public bool IsClosed => _closed || IsDetached;

    /// <summary>Raised when the window has closed and its document is gone: the host removes the tab.</summary>
    public event Action<Navigable>? Closed;

    /// <summary>
    /// Closes the window at once: the navigation in progress is given up, the document is unloaded (without asking through
    /// <c>beforeunload</c>) and discarded, and <see cref="Closed"/> is raised.
    /// </summary>
    public void Close()
    {
        // A frame goes with its element, not by being closed.
        if (_destroyed || Parent is not null)
        {
            return;
        }

        _destroyed = true;
        _closed = true;
        Stop();
        DiscardAllKept();
        _loading?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, _active.DocumentUrl, _loading.Status));
        _loading = null;
        var documents = new List<ScriptingContext>();
        CollectDocuments(documents);
        using (_active.MakeCurrent())
        {
            _unloading = true;
            try
            {
                UnloadDocument(_active);
            }
            finally
            {
                _unloading = false;
            }
        }

        ReleaseWrappers(documents);
        _group.Remove(this);
        foreach (Navigable other in _group)
        {
            if (other._opener is { } opener && ReferenceEquals(opener.Top, this))
            {
                other._opener = null;
            }
        }

        if (_openedByScript)
        {
            _opened.Open--;
        }

        _opener = null;
        _group = [this];
        History.KeepOnlyCurrent();
        InitScripts.Clear();
        Closed?.Invoke(this);
    }

    private bool _destroyed;

    // The host lets go of the page: the documents of this window, its frames and the windows it opened are discarded. No event is fired and no
    // script runs, unlike <see cref="Close"/>.
    internal void Abandon()
    {
        foreach (Navigable window in _group.ToArray())
        {
            if (window._destroyed)
            {
                continue;
            }

            window._destroyed = true;
            window._closed = true;
            window.Stop();
            window._loading = null;
            var engines = new List<ScriptingContext>();
            window.AbandonTree(engines);
            ReleaseWrappers(engines);
            window.InitScripts.Clear();
        }
    }

    private void AbandonTree(List<ScriptingContext> discarded)
    {
        foreach (Navigable child in _children)
        {
            child.Stop();
            child.AbandonTree(discarded);
        }

        _children.Clear();
        if (_active is not null)
        {
            discarded.Add(_active);
            _active.Discard();
        }
    }

    private void CollectDocuments(List<ScriptingContext> into)
    {
        foreach (Navigable child in _children)
        {
            child.CollectDocuments(into);
        }

        if (_active is not null)
        {
            into.Add(_active);
        }
    }

    // An engine none of whose documents is left is done with. It remembers which script object stands for which host object, and through that a
    // host object that lives on (a service shared by pages) would keep the whole engine.
    private static void ReleaseWrappers(List<ScriptingContext> discarded)
    {
        foreach (ScriptingContext context in discarded)
        {
            if (context.Agent.LiveDocuments == 0)
            {
                context.Engine.ReleaseWrappers();
            }
        }
    }

    /// <summary>
    /// Closes the window if its page lets it: <c>beforeunload</c> fires first and, when a listener asks to stay, the user is asked
    /// (<see cref="WebHost.Dialogs"/>, else <see cref="INavigationPolicy.ConfirmLeave"/>). Returns false when the window stays.
    /// </summary>
    public bool TryClose()
    {
        if (_destroyed)
        {
            return true;
        }

        if (Parent is not null)
        {
            return false;
        }

        using (_active.MakeCurrent())
        {
            if (!ConfirmUnload(_active, new NavigationRequest(new Uri("about:blank"), NavigationKind.Replace)))
            {
                return false;
            }
        }

        Close();
        return true;
    }

    /// <summary>Whether this host opens tabs with Meta rather than Control.</summary>
    internal bool MetaKeyOpensTabs => _host.Windows?.MetaKeyOpensTabs ?? false;

    // window.close(): HTML §7.3.3. Only a window a page opened, or one with no history, closes, and only where a host can take the tab away.
    internal void CloseFromScript()
    {
        if (IsClosed || Parent is not null || _host.Windows is null || !(_openedByScript || History.Entries.Count == 1))
        {
            return;
        }

        _closed = true;
        _active.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (!TryClose())
            {
                _closed = false;
            }
        });
    }

    /// <summary>
    /// The rules for choosing a navigable (HTML §7.3.1.7) for a document of this window or frame: itself, a frame or window it may name, or a
    /// new window the host makes. Null when a new window is needed and there is no host for one or it is blocked.
    /// </summary>
    internal Navigable? ChooseTarget(ScriptingContext source, string name, Uri? url, bool noOpener, bool noReferrer, out bool created, WindowFeatures? features = null,
        WindowDisposition disposition = WindowDisposition.Default)
    {
        created = false;
        if (name.Length == 0 || IsKeyword(name, "_self"))
        {
            return this;
        }

        // A top-level window is its own parent and top.
        if (IsKeyword(name, "_parent"))
        {
            return Parent ?? this;
        }

        if (IsKeyword(name, "_top"))
        {
            return Top;
        }

        bool blank = IsKeyword(name, "_blank");
        if (!blank && FindByName(source, name) is { } named)
        {
            return named;
        }

        Navigable top = Top;
        if (_host.Windows is not { } windows || top._destroyed || _unloading || top._unloading || !ReferenceEquals(source, _active) || top._opened.Open >= windows.MaxOpenWindows
            || (source.Sandbox & SandboxFlags.Popups) != 0)
        {
            return null;
        }

        bool activated = source.Dom?.Activation.TryConsume() ?? false;
        if (activated)
        {
            // HTML "consume user activation": of every document of the window.
            Html.Fullscreen.ConsumeActivation(top);
        }
        if (!activated && !windows.AllowsPopups)
        {
            return null;
        }

        var request = new WindowOpenRequest(this, url, blank ? string.Empty : name)
        {
            Disposition = disposition,
            NoOpener = noOpener,
            NoReferrer = noReferrer,
            UserActivation = activated,
            Popup = features?.Popup ?? false,
            Width = features?.Width,
            Height = features?.Height,
            Left = features?.Left,
            Top = features?.Top,
        };
        if (windows.Open(request) is not { } window)
        {
            return null;
        }

        if (window == this || window.Parent is not null || window._openedByScript || !window._initialBlank || window.IsClosed)
        {
            throw new InvalidOperationException("IWindowHost.Open must return a new Navigable.");
        }

        created = true;
        top._opened.Open++;
        window._openedByScript = true;
        // A window without an opener is a tab whatever else was asked, as browsers have it.
        window.IsPopup = request.Popup && !noOpener;
        window._opened = top._opened;
        window.Name = request.Name;
        if ((source.Sandbox & SandboxFlags.PopupsEscape) != 0)
        {
            window._openedSandbox = window.Sandbox = source.Sandbox;
        }

        if (!noOpener)
        {
            window._related = top._related = true;
            window._opener = this;
            top._group.Add(window);
            window._group = top._group;
        }

        window.ShowInitialBlank(noOpener ? null : source);
        return window;
    }

    // HTML "find a navigable by target name": this one and what it nests, then its whole page, then the other windows of the group.
    private Navigable? FindByName(ScriptingContext source, string name)
    {
        Navigable? Find(Navigable n)
        {
            if (n.Name == name && !n.IsClosed && IsFamiliarWith(n, 0) && n.MayBeNavigatedBy(source))
            {
                return n;
            }

            foreach (Navigable child in n._children)
            {
                if (Find(child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        Navigable top = Top;
        if ((Find(this) ?? Find(top)) is { } near)
        {
            return near;
        }

        foreach (Navigable other in top._group)
        {
            if (other != top && Find(other) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool IsKeyword(string name, string keyword) => string.Equals(name, keyword, StringComparison.OrdinalIgnoreCase);

    // HTML "familiar with": the same origin as it or a page around it, this page itself, or familiar with whoever opened the other.
    private bool IsFamiliarWith(Navigable other, int depth)
    {
        if (other == this || other == Top)
        {
            return true;
        }

        for (Navigable? n = other; n is not null; n = n.Parent)
        {
            if (OriginAccess.SameOrigin(_active, n._active))
            {
                return true;
            }
        }

        return depth < MaxOpenerDepth && other.Parent is null && other.Opener is { } opener && IsFamiliarWith(opener, depth + 1);
    }

    // The initial about:blank of an opened window has its creator's origin (HTML §7.1.1), which the document the host's Create made cannot have.
    private void ShowInitialBlank(ScriptingContext? creator)
    {
        ScriptingContext old = _active;
        var parser = new RecursiveAI.OneHtml.Parsing.IncrementalParser(new RecursiveAI.OneHtml.Parsing.IncrementalParserOptions { ContentType = "text/html; charset=utf-8", ScriptingEnabled = _host.Settings.ScriptingEnabled });
        ScriptAgent? agent = (Sandbox & SandboxFlags.Origin) != 0 ? null : creator?.Agent;
        var context = new ScriptingContext(_host, new Uri("about:blank"), parser.Document, creator, agent, this);
        if (creator is not null && agent is null)
        {
            context.InheritPolicy(creator);
        }

        if (creator?.DocumentObject is { } creating)
        {
            context.FallbackBaseUrl = creating.BaseUrl;
        }

        DocumentCreated?.Invoke(context);
        old.Discard();
        SessionHistoryEntry entry = History.Entries[History.Index];
        History.Entries[History.Index] = new SessionHistoryEntry(entry.Url, null, ScrollRestoration.Auto, context.DocumentId) { Origin = context.OriginString };
        _active = context;
        _proxies.Clear();
        _proxies[context.Agent] = (context.Realm.Js, context.WindowProxyObject!, false);

        using IDisposable scope = context.MakeCurrent();
        DocumentActivated?.Invoke(context);

        // As a frame's initial document, it has html, head and body at once; loading ends in a later task.
        DocumentParser loader = context.Parser!;
        loader.Attach(parser);
        loader.FeedNow("<html><head></head><body>");
        RunInitScripts(context);
        loader.End();
    }

    /// <summary>
    /// A navigation a document of some window asks of this one (a target, or a handle it holds). It runs as a task of this window's loop.
    /// </summary>
    internal void NavigateFrom(ScriptingContext source, NavigationRequest request)
    {
        _active.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (IsClosed || source.LeftBehind)
            {
                return;
            }

            if (ReferenceEquals(source, _active))
            {
                Navigate(source, request);
            }
            else if (MayBeNavigatedBy(source) && (request.Url.Scheme != "javascript" || OriginAccess.SameOrigin(source, _active))
                && !TryScrollToFragment(request))
            {
                // The asker is the document that was given, not the one whose task this is.
                _ = Start(source, request, initiator: source);
            }
        });
    }

    // A GET of the active URL with another fragment scrolls within the document and loads nothing.
    private bool TryScrollToFragment(NavigationRequest request)
    {
        if (request.Method != "GET" || request.Download is not null || request.Url.Fragment.Length == 0 || _initialBlank
            || UrlParser.Parse(request.Url.AbsoluteUri, null) is not { } url
            || url.Serialize(excludeFragment: true) != _active.SessionHistory.Url.Serialize(excludeFragment: true))
        {
            return false;
        }

        _active.SessionHistory.Navigate(url, request.Kind == NavigationKind.Replace);
        return true;
    }
}
