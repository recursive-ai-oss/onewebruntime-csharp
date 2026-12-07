using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Navigation;

/// <summary>
/// A top-level traversable navigable (HTML §7.3): the thing a tab or an app window is. It shows one document at a time, keeps the session history
/// of every document it has shown, and navigates between them itself: it fetches through <see cref="WebHost.Resolver"/>, builds the new document and
/// its script environment, runs the unload and load steps in their spec order, and keeps <see cref="WindowProxy"/> the same object throughout.
/// </summary>
/// <remarks>
/// <para><b>What starts a navigation.</b> <c>location</c> assignments, <c>location.replace</c> and <c>reload()</c>, a click on <c>a</c> or <c>area</c>,
/// <c>history.go</c> and its relatives when the target entry belongs to another document, a <c>javascript:</c> URL, and the C# methods
/// <see cref="NavigateAsync"/>, <see cref="ReloadAsync"/> and <see cref="TraverseAsync"/>. A navigation that started later replaces one that is still
/// loading (HTML §7.4.2.2 step "set the ongoing navigation"). <see cref="WebHost.NavigationPolicy"/> may veto or take over any of them first.</para>
/// <para><b>Event order</b> when the response arrives: in the old document <c>pagehide</c> then <c>unload</c> (after <c>beforeunload</c>, which fires when the
/// navigation starts); in the new one <c>DOMContentLoaded</c>, <c>load</c> and <c>pageshow</c>. There is no back/forward cache: going back loads the
/// entry's URL again and <c>pageshow.persisted</c> is always false.</para>
/// <para>Without a navigable, a document hands navigations to <see cref="WebHost.Navigation"/> and stays as it is until the host acts.</para>
/// <para>Threading: create it on the host's event-loop thread and call everything there; the returned tasks complete on that thread.</para>
/// </remarks>
public sealed class Navigable
{
    private readonly WebHost _host;
    private readonly WindowProxy _proxy;
    private ScriptingContext _active;
    private JsObject? _proxyObject;
    private Pending? _pending;
    private long _navigationIds;
    private bool _loading;

    private Navigable(WebHost host, ScriptingContext? existing)
    {
        _host = host;
        _proxy = new WindowProxy(this);
        History = new TraversableHistory();
        // The initial document (HTML §7.3.1 "create a new top-level traversable"): an empty about:blank with its own opaque origin, or the
        // document the host already built.
        ScriptingContext context = existing ?? new ScriptingContext(host, new Uri("about:blank"), MutableDocument.Parse(string.Empty), null);
        context.Navigable = this;
        History.Entries.Add(new SessionHistoryEntry(UrlParser.Parse(context.DocumentUrl.AbsoluteUri, null) ?? UrlParser.Parse("about:blank", null)!, null, ScrollRestoration.Auto, context.DocumentId));
        _active = context;
        _proxyObject = context.WindowProxyObject;
    }

    /// <summary>Creates a top-level navigable showing an empty <c>about:blank</c> document.</summary>
    /// <param name="host">The host seams; <see cref="WebHost.SynchronizationContext"/> (or the current context) is the event-loop thread.</param>
    /// <exception cref="InvalidOperationException">There is no synchronization context for the event loop.</exception>
    public static Navigable Create(WebHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new Navigable(host, null);
    }

    /// <summary>
    /// Makes a navigable of a document the host built itself (a headless page parses its first document with its own steps): the document becomes
    /// the first entry of a new session history and from now on navigates through the returned navigable. Call it before any script of the
    /// document uses <c>history</c> or <c>location</c>.
    /// </summary>
    /// <param name="document">The environment of the document; its <see cref="ScriptingContext.Navigable"/> must not be taken.</param>
    /// <exception cref="InvalidOperationException">The document already belongs to a navigable or already used its session history.</exception>
    public static Navigable Adopt(ScriptingContext document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Navigable is not null || document.HasSessionHistory)
        {
            throw new InvalidOperationException("The document already belongs to a navigable or has used its own session history.");
        }

        return new Navigable(document.Host, document);
    }

    internal TraversableHistory History { get; }

    /// <summary>The host seams this navigable and every document it shows use.</summary>
    public WebHost Host => _host;

    /// <summary>The proxy for the active document's window; the same object for the life of the navigable.</summary>
    public WindowProxy WindowProxy => _proxy;

    /// <summary>The script environment of the active document: its event loop, realm and window.</summary>
    public ScriptingContext ActiveContext => _active;

    /// <summary>The window of the active document.</summary>
    public Window ActiveWindow => _active.WindowObject;

    /// <summary>True from the start of a navigation until it ends: its response is being fetched, or the new document is loading.</summary>
    public bool IsNavigating => _pending is not null || _loading;

    /// <summary>The number of entries in the session history (<c>history.length</c>), counting every document.</summary>
    public int HistoryLength => History.Entries.Count;

    /// <summary>The index of the active entry, from 0.</summary>
    public int HistoryIndex => History.Index;

    /// <summary>The URLs of the session history entries, oldest first.</summary>
    public IReadOnlyList<Uri> HistoryUrls
    {
        get
        {
            var urls = new List<Uri>(History.Entries.Count);
            foreach (SessionHistoryEntry e in History.Entries)
            {
                urls.Add(SessionHistory.AsUri(e.Url));
            }

            return urls;
        }
    }

    /// <summary>
    /// Raised when the environment of a new document exists and nothing has run in it yet: the place for a host to attach what it keeps per
    /// document (an error observer, a layout provider, a console). The document is not active yet; it becomes active in the same task, right after
    /// the old one was unloaded.
    /// </summary>
    public event Action<ScriptingContext>? DocumentCreated;

    /// <summary>Raised when a new document became the active one, after the old one was unloaded and before it starts parsing.</summary>
    public event Action<ScriptingContext>? DocumentActivated;

    /// <summary>Raised after the new document's <c>load</c> event and <c>pageshow</c>, just before the navigation's task completes.</summary>
    public event Action<ScriptingContext>? DocumentLoaded;

    // ---- starting a navigation ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Navigates to <paramref name="url"/> (HTML §7.4.2.2 "navigate") as if a link to it was followed: fetch, unload the document, show the new one.
    /// The task completes after the new document's <c>load</c> event and <c>pageshow</c>, or when the navigation ends otherwise.
    /// </summary>
    /// <param name="url">An absolute URL; <c>about:blank</c>, <c>data:</c> and <c>javascript:</c> URLs are handled here, the rest through the resolver.</param>
    /// <param name="kind"><see cref="NavigationKind.Push"/> adds a history entry, <see cref="NavigationKind.Replace"/> replaces the active one.</param>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not absolute, or <paramref name="kind"/> is not Push or Replace.</exception>
    public Task<NavigationResult> NavigateAsync(Uri url, NavigationKind kind = NavigationKind.Push)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("The URL must be absolute.", nameof(url));
        }

        if (kind is not (NavigationKind.Push or NavigationKind.Replace))
        {
            throw new ArgumentException("Use ReloadAsync or TraverseAsync.", nameof(kind));
        }

        return Start(null, new NavigationRequest(url, kind));
    }

    /// <summary>Loads the active document's URL again (HTML §7.4.2.? "reload"); the history entry and its state stay.</summary>
    public Task<NavigationResult> ReloadAsync() => Start(null, new NavigationRequest(_active.DocumentUrl, NavigationKind.Reload));

    /// <summary>
    /// Moves through the session history by <paramref name="delta"/> entries (HTML §7.4.6.1 "traverse the history by a delta"), like <c>history.go</c>.
    /// A target outside the history ends as <see cref="NavigationOutcome.Cancelled"/>; a target in the same document is traversed in place.
    /// </summary>
    /// <param name="delta">Entries to move; negative is back, 0 reloads.</param>
    public Task<NavigationResult> TraverseAsync(int delta)
    {
        if (delta == 0)
        {
            return ReloadAsync();
        }

        int target = History.Index + delta;
        if (target < 0 || target >= History.Entries.Count)
        {
            return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
        }

        var done = new TaskCompletionSource<NavigationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _active.Loop.QueueTask(TaskSource.HistoryTraversal, () =>
        {
            // The same steps history.go takes: the entry's document decides whether this is an in-place move or a load.
            int now = History.Index + delta;
            if (now < 0 || now >= History.Entries.Count)
            {
                done.TrySetResult(new NavigationResult(NavigationOutcome.Cancelled, _active.DocumentUrl));
            }
            else if (History.Entries[now].DocumentId == _active.DocumentId)
            {
                _active.SessionHistory.TraverseInDocument(now);
                done.TrySetResult(new NavigationResult(NavigationOutcome.Completed, _active.DocumentUrl));
            }
            else
            {
                Start(null, new NavigationRequest(SessionHistory.AsUri(History.Entries[now].Url), NavigationKind.Traverse), now).ContinueWith(
                    t => done.TrySetResult(t.Result), TaskContinuationOptions.ExecuteSynchronously);
            }
        });
        return done.Task;
    }

    // Called by the document: a navigation it asked for (HTML §7.4.2.2).
    internal void Navigate(ScriptingContext source, NavigationRequest request)
    {
        // A document that is no longer active cannot navigate (HTML "fully active").
        if (ReferenceEquals(source, _active) && !source.IsDiscarded)
        {
            _ = Start(source, request);
        }
    }

    // Called by the document's session history: the target entry belongs to another document.
    internal void TraverseTo(ScriptingContext source, int target)
    {
        if (ReferenceEquals(source, _active) && !source.IsDiscarded)
        {
            _ = Start(source, new NavigationRequest(SessionHistory.AsUri(History.Entries[target].Url), NavigationKind.Traverse), target);
        }
    }

    private sealed class Pending(long id, ScriptingContext? source, NavigationRequest request, int target)
    {
        internal long Id { get; } = id;

        internal ScriptingContext? Source { get; } = source;

        internal NavigationRequest Request { get; } = request;

        /// <summary>The history index a traversal goes to, else -1.</summary>
        internal int Target { get; } = target;

        internal CancellationTokenSource Cancel { get; } = new();

        internal TaskCompletionSource<NavigationResult> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // HTML §7.4.2.2 "navigate", with the steps that apply to a top-level traversable and no form data.
    private Task<NavigationResult> Start(ScriptingContext? source, NavigationRequest request, int target = -1)
    {
        ScriptingContext active = _active;
        Uri stay = active.DocumentUrl;
        if (_host.NavigationPolicy is { } policy)
        {
            switch (policy.Decide(request))
            {
                case NavigationDecision.Cancel:
                    return Task.FromResult(new NavigationResult(NavigationOutcome.Cancelled, stay));
                case NavigationDecision.Handled:
                    return Task.FromResult(new NavigationResult(NavigationOutcome.Handled, stay));
            }
        }

        // Step "set navigable's ongoing navigation to navigationId": whatever was loading ends here, so the latest navigation wins.
        _pending?.Cancel.Cancel();
        _pending?.Done.TrySetResult(new NavigationResult(NavigationOutcome.Superseded, stay));
        var pending = new Pending(++_navigationIds, source, request, target);
        _pending = pending;

        if (request.Url.Scheme == "javascript")
        {
            // Step "If url's scheme is javascript": queue the evaluation; no beforeunload and no fetch.
            active.Loop.QueueTask(TaskSource.DomManipulation, () => RunJavascriptUrl(pending));
            return pending.Done.Task;
        }

        // Step "check if unloading is user-canceled": beforeunload fires now, in the task that navigates. The host's prompt decides what a
        // listener that asks to stay gets (without a policy there is no prompt and the document is left).
        if (!ConfirmUnload(active, request))
        {
            Finish(pending, NavigationOutcome.Cancelled, stay);
            return pending.Done.Task;
        }

        _ = LoadAsync(pending);
        return pending.Done.Task;
    }

    private bool ConfirmUnload(ScriptingContext active, NavigationRequest request)
    {
        BeforeUnloadEvent e = BeforeUnloadEvent.Create();
        active.WindowObject.DispatchEventReportingErrors(e, active.Loop);
        return !e.DefaultPrevented || (_host.NavigationPolicy?.ConfirmLeave(request) ?? true);
    }

    private void Finish(Pending pending, NavigationOutcome outcome, Uri url)
    {
        if (ReferenceEquals(_pending, pending))
        {
            _pending = null;
        }

        pending.Done.TrySetResult(new NavigationResult(outcome, url));
    }

    private bool IsLive(Pending pending) => ReferenceEquals(_pending, pending);

    // ---- javascript: URLs (HTML §7.4.2.? "navigate to a javascript: URL") ---------------------------------------------------

    private void RunJavascriptUrl(Pending pending)
    {
        if (!IsLive(pending))
        {
            return;
        }

        ScriptingContext active = _active;
        UrlRecord? record = UrlParser.Parse(pending.Request.Url.AbsoluteUri, null);
        string text = record?.Serialize() ?? pending.Request.Url.AbsoluteUri;
        string source = PercentEncoding.Utf8DecodeWithoutBom(PercentEncoding.Decode(text["javascript:".Length..]));
        if (!active.TryEvaluateClassic(source, active.DocumentUrl.AbsoluteUri, out JsValue result) || !result.IsString || !IsLive(pending))
        {
            // An exception is reported; a result that is not a string leaves the document as it is.
            Finish(pending, NavigationOutcome.NoDocument, active.DocumentUrl);
            return;
        }

        // The string is the new document's markup, served as text/html at the document's own URL, replacing the active entry.
        string html = active.Realm.Js.ToDisplayString(result);
        var response = new Response(System.Text.Encoding.UTF8.GetBytes(html), "text/html", active.DocumentUrl);
        Commit(pending, response, NavigationKind.Replace, active);
    }

    // ---- the fetch and what its response becomes ---------------------------------------------------------------------------

    private sealed record Response(byte[] Bytes, string MimeType, Uri Url, int Status = 200);

    private async Task LoadAsync(Pending pending)
    {
        ScriptingContext active = _active;
        try
        {
            Task<Response?> fetch = FetchAsync(pending, pending.Cancel.Token);
            Response? response;
            // The continuation runs as a task of the document that is still active, so ordering against its timers and messages is the event loop's.
            response = await active.Environment.OnLoop(fetch).ConfigureAwait(false);
            if (!IsLive(pending))
            {
                return;
            }

            if (response is null)
            {
                Finish(pending, NavigationOutcome.Failed, active.DocumentUrl);
                return;
            }

            if (response.Status is 204 or 205)
            {
                Finish(pending, NavigationOutcome.NoContent, active.DocumentUrl);
                return;
            }

            Commit(pending, response, pending.Request.Kind, pending.Source ?? active);
        }
        catch (Exception e) when (e is ResourceResolverException or OperationCanceledException or IOException or UriFormatException)
        {
            if (IsLive(pending))
            {
                Finish(pending, NavigationOutcome.Failed, active.DocumentUrl);
            }
        }
    }

    private async Task<Response?> FetchAsync(Pending pending, CancellationToken token)
    {
        Uri url = pending.Request.Url;
        switch (url.Scheme)
        {
            case "about":
                // about:blank is an empty HTML document; any other about: URL is not something to load (HTML §7.4.2.? "about:blank" special case).
                return url.AbsoluteUri.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) ? new Response([], "text/html", url) : null;
            case "data":
                {
                    UrlRecord? record = UrlParser.Parse(url.AbsoluteUri, null);
                    DataUrl.Result? data = record is null ? null : DataUrl.Process(record);
                    return data is null ? null : new Response(data.Body, EssenceOf(data.MimeType), url);
                }
        }

        // The fragment is not part of what is requested (Fetch "fetch" step: the request URL's fragment is not sent).
        Uri requested = url.Fragment.Length > 0 ? new UriBuilder(url) { Fragment = string.Empty }.Uri : url;
        var request = new ResourceRequest(requested, ResourceKind.Document) { Mode = "navigate", InitiatorOrigin = pending.Source?.OriginString };
        using ResourceResponse response = await _host.Resolver.FetchAsync(request, token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        await response.Body.CopyToAsync(buffer, token).ConfigureAwait(false);
        string type = "text/html";
        foreach (KeyValuePair<string, string> h in response.Headers)
        {
            if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                type = EssenceOf(h.Value);
                break;
            }
        }

        // A redirect keeps the fragment of the URL it started from (URL Standard / Fetch "HTTP-redirect fetch").
        Uri final = response.FinalUrl ?? requested;
        if (final.Fragment.Length == 0 && url.Fragment.Length > 0)
        {
            final = new UriBuilder(final) { Fragment = url.Fragment[1..] }.Uri;
        }

        return new Response(buffer.ToArray(), type, final, response.Status);
    }

    private static string EssenceOf(string contentType)
    {
        int semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
        string essence = (semicolon < 0 ? contentType : contentType[..semicolon]).Trim().ToLowerInvariant();
        return essence.Length == 0 ? "text/html" : essence;
    }

    // ---- committing the new document (HTML §7.4.2.? "attempt to populate the history entry's document", "finalize a cross-document navigation") --

    private void Commit(Pending pending, Response response, NavigationKind kind, ScriptingContext creator)
    {
        ScriptingContext old = _active;
        string? xml = null;
        string markup;
        string text = Decode(response.Bytes);
        switch (response.MimeType)
        {
            case "text/html":
                markup = text;
                break;
            case "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml":
                xml = response.MimeType;
                markup = text;
                break;
            case "text/plain":
                // A plain text document (HTML §7.4.2.? "plaintext" / "Page displaying text"): the text in a <pre>.
                markup = "<!DOCTYPE html><html><head><meta name=\"color-scheme\" content=\"light dark\"></head><body><pre style=\"word-wrap: break-word; white-space: pre-wrap;\">" + System.Net.WebUtility.HtmlEncode(text) + "</pre></body></html>";
                break;
            default:
                if (response.MimeType.StartsWith("image/", StringComparison.Ordinal))
                {
                    // An image document (HTML §7.4.2.? "Page displaying an image"): the image in an <img>, loaded from the same URL.
                    markup = "<!DOCTYPE html><html><head><meta name=\"viewport\" content=\"width=device-width\"></head><body><img src=\"" + System.Net.WebUtility.HtmlEncode(response.Url.AbsoluteUri) + "\"></body></html>";
                    break;
                }

                Finish(pending, NavigationOutcome.Unsupported, old.DocumentUrl);
                return;
        }

        MutableDocument document;
        IncrementalParser? parser = null;
        if (xml is null)
        {
            parser = new IncrementalParser(new IncrementalParserOptions { ContentType = "text/html; charset=utf-8" });
            document = parser.Document;
        }
        else
        {
            document = MutableDocument.ParseXml(markup, xml);
        }

        // about:blank takes its creator's origin (HTML §7.1.1); every other URL has its own.
        var context = new ScriptingContext(_host, response.Url, document, creator) { Navigable = this };
        DocumentCreated?.Invoke(context);

        // Unload the old document (HTML §7.4.? "unload a document"): pagehide, then unload, then its loop and timers end.
        UnloadDocument(old);

        // The history step (HTML §7.4.6.2 "update the session history with the new entry").
        UrlRecord entryUrl = UrlParser.Parse(response.Url.AbsoluteUri, null) ?? throw new InvalidOperationException("The response URL is not a URL.");
        SessionHistoryEntry current = History.Entries[History.Index];
        switch (kind)
        {
            case NavigationKind.Replace:
                History.Entries[History.Index] = new SessionHistoryEntry(entryUrl, null, current.ScrollRestoration, context.DocumentId);
                break;
            case NavigationKind.Reload:
                History.Entries[History.Index] = new SessionHistoryEntry(entryUrl, current.State, current.ScrollRestoration, context.DocumentId);
                break;
            case NavigationKind.Traverse:
                History.Index = pending.Target;
                SessionHistoryEntry target = History.Entries[pending.Target];
                History.Entries[pending.Target] = new SessionHistoryEntry(entryUrl, target.State, target.ScrollRestoration, context.DocumentId);
                break;
            default:
                History.Entries.RemoveRange(History.Index + 1, History.Entries.Count - History.Index - 1);
                History.Entries.Add(new SessionHistoryEntry(entryUrl, null, ScrollRestoration.Auto, context.DocumentId));
                History.Index++;
                break;
        }

        _active = context;
        if (_proxyObject is { } proxy)
        {
            context.AdoptWindowProxy(proxy);
        }
        else
        {
            _proxyObject = context.WindowProxyObject;
        }

        _pending = null;
        _loading = true;
        DocumentActivated?.Invoke(context);

        // The load (HTML §13.2.? "the end"): the parser's own steps fire DOMContentLoaded and load; pageshow follows load (§7.4.? "completely finish loading").
        context.LoadEventDispatched = () =>
        {
            context.LoadEventDispatched = null;
            _loading = false;
            var shown = new PageTransitionEvent("pageshow", new PageTransitionEventInit { Persisted = false });
            context.WindowObject.DispatchEventReportingErrors(shown, context.Loop);
            DocumentLoaded?.Invoke(context);
            pending.Done.TrySetResult(new NavigationResult(NavigationOutcome.Completed, context.DocumentUrl));
        };
        DocumentParser loader = context.Parser!;
        if (parser is null)
        {
            loader.AttachParsed();
        }
        else
        {
            loader.Attach(parser);
            loader.Feed(markup);
            loader.End();
        }
    }

    private static string Decode(byte[] bytes)
    {
        // Byte order mark, else UTF-8: the same rule the headless host applies. Legacy encodings are a documented gap.
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // HTML §7.4.? "unload a document" for a top-level document: pagehide (persisted false), unload, then the document is discarded.
    private static void UnloadDocument(ScriptingContext old)
    {
        Window window = old.WindowObject;
        window.DispatchEventReportingErrors(new PageTransitionEvent("pagehide", new PageTransitionEventInit { Persisted = false }), old.Loop);
        window.DispatchEventReportingErrors(new Dom.Event("unload"), old.Loop);
        old.Discard();
    }
}
