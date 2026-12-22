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
    // The most windows that one first window and those it opened can have open at once.
    private const int MaxOpenedWindows = 20;

    private sealed class OpenedCount
    {
        internal int Open;
    }

    // Shared by a window and everything opened from it, noopener or not: what the limit counts.
    private OpenedCount _opened = new();

    // The browsing context group: the windows a target name can find. A noopener window starts its own.
    private List<Navigable> _group = null!;

    private bool _openedByScript;

    /// <summary>The window's name, which link and form targets and <c>window.open</c> find it by.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The window that opened this one, or null: it was not opened by a page, was opened with <c>noopener</c>, or either window let go.</summary>
    public Navigable? Opener { get; private set; }

    /// <summary>True once the window was closed, by <see cref="Close"/> or by script; it cannot navigate any more.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Raised when the window has closed and its document is gone: the host removes the tab.</summary>
    public event Action<Navigable>? Closed;

    /// <summary>
    /// Closes the window at once: the navigation in progress is given up, the document is unloaded (without asking through
    /// <c>beforeunload</c>) and discarded, and <see cref="Closed"/> is raised.
    /// </summary>
    public void Close()
    {
        if (_destroyed)
        {
            return;
        }

        _destroyed = true;
        IsClosed = true;
        Stop();
        _loading?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, _active.DocumentUrl, _loading.Status));
        _loading = null;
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

        _group.Remove(this);
        foreach (Navigable other in _group)
        {
            if (other.Opener == this)
            {
                other.Opener = null;
            }
        }

        if (_openedByScript)
        {
            _opened.Open--;
        }

        Opener = null;
        _group = [this];
        History.KeepOnlyCurrent();
        InitScripts.Clear();
        Closed?.Invoke(this);
    }

    private bool _destroyed;

    // window.close(): HTML §7.3.3. Only a window a page opened, or one with no history, closes, and only where a host can take the tab away.
    internal void CloseFromScript()
    {
        if (IsClosed || _host.Windows is null || !(_openedByScript || History.Entries.Count == 1))
        {
            return;
        }

        IsClosed = true;
        _active.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (!ConfirmUnload(_active, new NavigationRequest(new Uri("about:blank"), NavigationKind.Replace)))
            {
                IsClosed = false;
                return;
            }

            Close();
        });
    }

    /// <summary>
    /// The rules for choosing a navigable (HTML §7.3.1.7) for a document of this window: itself, a window it may name, or a new one the host
    /// makes. Null when a new window is needed and there is no host for one or it is blocked.
    /// </summary>
    internal Navigable? ChooseTarget(ScriptingContext source, string name, Uri? url, bool noOpener, bool noReferrer, out bool created)
    {
        created = false;
        // A top-level window is its own parent and top.
        if (name.Length == 0 || IsKeyword(name, "_self") || IsKeyword(name, "_parent") || IsKeyword(name, "_top"))
        {
            return this;
        }

        bool blank = IsKeyword(name, "_blank");
        if (!blank)
        {
            if (Name == name)
            {
                return this;
            }

            foreach (Navigable other in _group)
            {
                if (other.Name == name && !other.IsClosed && IsFamiliarWith(other, 0))
                {
                    return other;
                }
            }
        }

        if (_host.Windows is not { } windows || _destroyed || !ReferenceEquals(source, _active) || _opened.Open >= MaxOpenedWindows)
        {
            return null;
        }

        bool activated = source.Dom?.Activation.TryConsume() ?? false;
        if (!activated && !windows.AllowsPopups)
        {
            return null;
        }

        var request = new WindowOpenRequest(this, url, blank ? string.Empty : name) { NoOpener = noOpener, NoReferrer = noReferrer, UserActivation = activated };
        if (windows.Open(request) is not { } window)
        {
            return null;
        }

        if (window == this || window._openedByScript || !window._initialBlank || window.IsClosed)
        {
            throw new InvalidOperationException("IWindowHost.Open must return a new Navigable.");
        }

        created = true;
        _opened.Open++;
        window._openedByScript = true;
        window._opened = _opened;
        window.Name = request.Name;
        if (!noOpener)
        {
            window.Opener = this;
            _group.Add(window);
            window._group = _group;
        }

        window.ShowInitialBlank(noOpener ? null : source);
        return window;
    }

    private static bool IsKeyword(string name, string keyword) => string.Equals(name, keyword, StringComparison.OrdinalIgnoreCase);

    // HTML "familiar with", for top-level windows: the same origin, or familiar with whoever opened the other.
    private bool IsFamiliarWith(Navigable other, int depth) =>
        other == this || OriginAccess.SameOrigin(_active, other._active)
        || (depth < MaxOpenedWindows && other.Opener is { } opener && IsFamiliarWith(opener, depth + 1));

    // The initial about:blank of an opened window has its creator's origin (HTML §7.1.1), which the document the host's Create made cannot have.
    private void ShowInitialBlank(ScriptingContext? creator)
    {
        ScriptingContext old = _active;
        var parser = new RecursiveAI.OneHtml.Parsing.IncrementalParser(new RecursiveAI.OneHtml.Parsing.IncrementalParserOptions { ContentType = "text/html; charset=utf-8" });
        var context = new ScriptingContext(_host, new Uri("about:blank"), parser.Document, creator) { Navigable = this };
        DocumentCreated?.Invoke(context);
        old.Discard();
        SessionHistoryEntry entry = History.Entries[History.Index];
        History.Entries[History.Index] = new SessionHistoryEntry(entry.Url, null, ScrollRestoration.Auto, context.DocumentId);
        _active = context;
        if (_proxyObject is { } proxy)
        {
            context.AdoptWindowProxy(proxy);
        }

        using IDisposable scope = context.MakeCurrent();
        DocumentActivated?.Invoke(context);
        for (int i = 0; i < InitScripts.Count; i++)
        {
            context.RunClassicScript(InitScripts[i], "init-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".js");
        }

        DocumentParser loader = context.Parser!;
        loader.Attach(parser);
        loader.Feed(string.Empty);
        loader.End();
    }

    /// <summary>
    /// A navigation a document of some window asks of this one (a target, or a handle it holds). It runs as a task of this window's loop.
    /// </summary>
    internal void NavigateFrom(ScriptingContext source, NavigationRequest request)
    {
        _active.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            if (IsClosed)
            {
                return;
            }

            if (ReferenceEquals(source, _active))
            {
                Navigate(source, request);
            }
            else if (!TryScrollToFragment(request))
            {
                _ = Start(source, request);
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
