using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using OneHtmlNode = RecursiveAI.OneHtml.Node;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;
using RecursiveAI.OneHtml;

namespace RecursiveAI.OneWebRuntime.Cssom;

/// <summary>
/// The style behaviour of one document: the CSSOM sheets of its <c>style</c> and <c>link</c> elements, the adopted sheets of its roots,
/// the cascade (OneHtml's <see cref="DocumentStyles"/> over the latest committed snapshot), <c>getComputedStyle</c> and the media
/// environment <c>matchMedia</c> reads.
/// </summary>
/// <remarks>
/// <para><b>Sheets follow the tree lazily.</b> Mutation hooks only note that style or link elements changed; the next read of
/// <c>styleSheets</c> (or a sheet's <c>ownerNode</c>, a computed style) walks the tree once and keeps a sheet object for as long as its
/// element and its text stay the same. A <c>link</c> element starts its fetch from the insertion hook.</para>
/// <para><b>CSSOM edits reach the cascade through the same commit model.</b> A constructed sheet is handed to OneHtml as a
/// <see cref="ConstructedStyleSheet"/> value each time it changes; a <c>style</c> element's sheet writes its serialization back as the
/// element's own sheet (<c>MutableNode.OwnSheet</c>, CSSOM §6.1), which changes neither its text nor its attributes; a <c>link</c>
/// sheet's text is what the cascade's resolver serves for that URL. The commit that follows restyles.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
internal sealed class StyleHost : MutationHooks, IDisposable
{
    private sealed class Entry(MutableNode node)
    {
        public MutableNode Node { get; } = node;

        public bool IsLink { get; set; }

        public string? Text { get; set; }

        public string Media { get; set; } = string.Empty;

        public string? Url { get; set; }

        public bool Failed { get; set; }

        /// <summary>The disabled content attribute as last seen; the sheet's flag follows it only when the attribute changes.</summary>
        public bool AttributeDisabled { get; set; }

        /// <summary>The text a CSSOM edit gave a style element's sheet, or null while the sheet is as parsed.</summary>
        public string? Edit { get; set; }

        /// <summary>The disabled flag last handed to OneHtml through the element's own sheet.</summary>
        public bool PushedDisabled { get; set; }

        public bool Loading { get; set; }

        public CSSStyleSheet? Sheet { get; set; }
    }

    private readonly DomHost _host;
    private readonly List<IDisposable> _registrations = [];
    private readonly Dictionary<ulong, Entry> _entries = [];
    private readonly Dictionary<string, string> _linkText = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, AdoptedList> _adopted = [];
    private readonly Dictionary<ulong, List<CSSStyleSheet>> _byRoot = [];
    private readonly List<WeakReference<MediaQueryList>> _lists = [];
    private bool _dirty = true;
    private long _resources;
    private long _stylesResources = -1;
    private WorkingSnapshot? _snapshot;
    private DocumentStyles? _styles;
    private MediaFeatures _stylesMedia = MediaFeatures.Default;
    private FormStateOverrides _stylesForm = FormStateOverrides.Empty;
    private bool _mediaStepRegistered;

    public StyleHost(DomHost host)
    {
        _host = host;
        _registrations.Add(host.Document.AddMutationHooks(this, "style"));
        _registrations.Add(host.Document.AddMutationHooks(this, "link"));
        host.Seams.Media.Changed += OnMediaChanged;
    }

    /// <summary>The media values queries are evaluated against now.</summary>
    public MediaFeatures Features => _host.Seams.Media.Features;

    public void Dispose()
    {
        foreach (IDisposable d in _registrations)
        {
            d.Dispose();
        }

        _host.Seams.Media.Changed -= OnMediaChanged;
    }

    // ---- hooks ----

    public override void InsertionSteps(MutableNode inserted)
    {
        _dirty = true;
        if (inserted.IsConnected && inserted.LocalName == "link")
        {
            // HTML "link types" / stylesheet: fetching starts when the element becomes connected.
            _host.Loop?.QueueMicrotask(() => StartLinkLoad(inserted));
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent) => _dirty = true;

    public override void ChildrenChangedSteps(MutableNode parent) => _dirty = true;

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        _dirty = true;
        if (element.LocalName == "link" && element.IsConnected && localName is "href" or "rel")
        {
            _host.Loop?.QueueMicrotask(() => StartLinkLoad(element));
        }
    }

    // ---- sheets ----

    private static bool HasRelToken(string? rel, string token)
    {
        if (rel is null)
        {
            return false;
        }

        foreach (string t in rel.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (t.Equals(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsStylesheetType(string? type) => string.IsNullOrEmpty(type) || type.Equals("text/css", StringComparison.OrdinalIgnoreCase);

    private static bool HasStylesheetRel(string? rel, out bool alternate)
    {
        alternate = false;
        bool found = false;
        if (rel is null)
        {
            return false;
        }

        foreach (string token in rel.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Equals("stylesheet", StringComparison.OrdinalIgnoreCase))
            {
                found = true;
            }
            else if (token.Equals("alternate", StringComparison.OrdinalIgnoreCase))
            {
                alternate = true;
            }
        }

        return found;
    }

    // HTML "create a potential-CORS request": without crossorigin a style sheet is a no-cors request with credentials.
    private ResourceRequest SheetRequest(string url, string? crossOrigin, string integrity) => new(new Uri(url), ResourceKind.Style)
    {
        Integrity = integrity,
        Mode = crossOrigin is null ? "no-cors" : "cors",
        Credentials = crossOrigin is null || crossOrigin.Equals("use-credentials", StringComparison.OrdinalIgnoreCase) ? "include" : "same-origin",
        InitiatorOrigin = _host.InitiatorOrigin,
    };

    private string? ResolveUrl(string href, string? baseUrl = null)
    {
        if (href.Length == 0)
        {
            return null;
        }

        try
        {
            // HTML "document base URL": the first base element with an href, else the document's address.
            Uri? b = baseUrl is not null ? new Uri(baseUrl, UriKind.Absolute)
                : Uri.TryCreate(_host.DocumentObject.BaseUrl, UriKind.Absolute, out Uri? documentBase) ? documentBase : _host.DocumentUrl;
            Uri uri = b is not null ? new Uri(b, href) : new Uri(href, UriKind.Absolute);
            return uri.GetLeftPart(UriPartial.Query);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>Brings the sheet objects in line with the tree.</summary>
    private void Sync()
    {
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        var seen = new HashSet<ulong>();
        _byRoot.Clear();
        Collect(_host.Document.Root, seen);
        List<ulong>? gone = null;
        foreach (KeyValuePair<ulong, Entry> kv in _entries)
        {
            if (!seen.Contains(kv.Key))
            {
                (gone ??= []).Add(kv.Key);
            }
        }

        if (gone is not null)
        {
            foreach (ulong k in gone)
            {
                Release(_entries[k]);
                _entries.Remove(k);
            }
        }
    }

    private static void Release(Entry e)
    {
        if (e.Sheet is not null)
        {
            e.Sheet.OwnerElementCore = null;
            e.Sheet.Host = null;
            e.Sheet = null;
            MutableNode node = e.Node;
            if ((e.Edit is not null || e.PushedDisabled) && !node.IsStale)
            {
                node.OwnSheet = null;
            }

            e.Edit = null;
            e.PushedDisabled = false;
        }
    }

    private void Collect(MutableNode start, HashSet<ulong> seen)
    {
        // Each root (the document, then every shadow root) gets its own list, in tree order.
        var stack = new Stack<MutableNode>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            MutableNode root = stack.Pop();
            var list = new List<CSSStyleSheet>();
            _byRoot[root.Key] = list;
            for (MutableNode n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
            {
                if (n.Kind != NodeKind.Element)
                {
                    continue;
                }

                if (!n.ShadowRoot.IsNull)
                {
                    stack.Push(n.ShadowRoot);
                }

                if (n.Namespace == ElementNamespace.Html && n.LocalName is "style" or "link")
                {
                    UpdateEntry(n, list, seen);
                }
            }
        }
    }

    private void UpdateEntry(MutableNode n, List<CSSStyleSheet> list, HashSet<ulong> seen)
    {
        ulong key = n.Key;
        if (!_entries.TryGetValue(key, out Entry? e))
        {
            e = new Entry(n) { IsLink = n.LocalName == "link" };
            _entries[key] = e;
        }

        seen.Add(key);
        string media = n.GetAttribute("media") ?? string.Empty;
        bool disabled = n.HasAttribute("disabled");
        bool created = false;
        Element? owner = _host.Wrap(n) as Element;
        if (owner is null)
        {
            return;
        }

        if (e.IsLink)
        {
            if (!HasStylesheetRel(n.GetAttribute("rel"), out bool alternate) || alternate || !IsStylesheetType(n.GetAttribute("type")))
            {
                Release(e);
                return;
            }

            string? url = ResolveUrl(n.GetAttribute("href") ?? string.Empty);
            if (!string.Equals(url, e.Url, StringComparison.Ordinal))
            {
                Release(e);
                e.Url = url;
                e.Failed = false;
            }

            if (url is not null && _linkText.TryGetValue(url, out string? text))
            {
                if (e.Sheet is null || e.Text != text || e.Media != media)
                {
                    Release(e);
                    e.Text = text;
                    e.Media = media;
                    e.Sheet = CSSStyleSheet.CreateOwned(this, owner, text, media, url, n.GetAttribute("title"));
                    created = true;
                }
            }
            else
            {
                Release(e);
            }
        }
        else
        {
            if (!IsStylesheetType(n.GetAttribute("type")))
            {
                Release(e);
                return;
            }

            string text = n.TextContent;
            if (e.Sheet is null || e.Text != text || e.Media != media)
            {
                Release(e);
                e.Text = text;
                e.Media = media;
                e.Sheet = CSSStyleSheet.CreateOwned(this, owner, text, media, null, n.GetAttribute("title"));
                created = true;
            }
        }

        if (e.Sheet is not null)
        {
            LoadImports(e.Sheet, 0, []);
            if (created || disabled != e.AttributeDisabled)
            {
                // The attribute is the initial state of sheet.disabled; after that the sheet's own flag lives on the element's sheet.
                e.AttributeDisabled = disabled;
                e.Sheet.DisabledCore = disabled;
                if (!created && (e.PushedDisabled || e.Edit is not null))
                {
                    PushOwnSheet(e, disabled);
                }
            }

            list.Add(e.Sheet);
        }
    }

    /// <summary>The sheet of a <c>style</c> or <c>link</c> element, or null (<c>sheet</c> of <c>LinkStyle</c>).</summary>
    public CSSStyleSheet? SheetOf(MutableNode element)
    {
        Sync();
        return _entries.TryGetValue(element.Key, out Entry? e) ? e.Sheet : null;
    }

    /// <summary>The sheets of a root (the document or a shadow root) from its <c>style</c> and <c>link</c> elements, in tree order.</summary>
    public IReadOnlyList<CSSStyleSheet> SheetsOf(MutableNode root)
    {
        Sync();
        return _byRoot.TryGetValue(root.Key, out List<CSSStyleSheet>? l) ? l : [];
    }

    // ---- publishing CSSOM edits ----

    /// <summary>A sheet's rules, media or disabled flag changed: send the new state to the cascade.</summary>
    public void SheetChanged(CSSStyleSheet sheet)
    {
        if (sheet.OwnerElementCore is { } owner)
        {
            Entry? e = _entries.GetValueOrDefault(owner.MNode.Key);
            if (e is null)
            {
                return;
            }

            string text = sheet.Serialize();
            LoadImports(sheet, 0, []);
            if (e.IsLink)
            {
                if (e.Url is not null)
                {
                    e.Text = text;
                    _linkText[e.Url] = text;
                    _resources++;
                    _host.Loop?.NoteWork();
                }
            }
            else if (!string.Equals(e.Edit ?? e.Text, text, StringComparison.Ordinal))
            {
                e.Edit = text;
                PushOwnSheet(e, sheet.DisabledCore);
                return;
            }

            if (sheet.DisabledCore != e.PushedDisabled)
            {
                PushOwnSheet(e, sheet.DisabledCore);
            }

            return;
        }

        if (sheet.OwnerRuleCore is not null && sheet.HrefCore is { } importedUrl)
        {
            // An imported sheet was edited: the cascade's resolver serves the new text for its URL.
            _linkText[importedUrl] = sheet.Serialize();
            _resources++;
            _host.Loop?.NoteWork();
            LoadImports(sheet, 0, []);
            return;
        }

        foreach (AdoptedList list in _adopted.Values)
        {
            if (list.Contains(sheet))
            {
                list.Push();
            }
        }
    }

    /// <summary>Hands the element's sheet state to OneHtml: the edited text of a <c>style</c> and the <c>disabled</c> flag (CSSOM §6.1), without touching the element's text or attributes.</summary>
    private static void PushOwnSheet(Entry e, bool disabled)
    {
        MutableNode node = e.Node;
        if (node.IsStale)
        {
            return;
        }

        e.PushedDisabled = disabled;
        ElementSheet? own = e.Edit is null && !disabled
            ? null
            : new ElementSheet(e.Edit is null ? null : new StylesheetResource(e.Edit), disabled);
        Node.Run(() => node.OwnSheet = own);
    }

    // ---- adopted style sheets ----

    /// <summary>The <c>adoptedStyleSheets</c> list of a document or shadow root, created on first use.</summary>
    public AdoptedList AdoptedOf(MutableNode root)
    {
        if (!_adopted.TryGetValue(root.Key, out AdoptedList? list))
        {
            list = new AdoptedList(this, root);
            _adopted[root.Key] = list;
        }

        return list;
    }

    public DomHost DomHost => _host;

    /// <summary>Names registered with <c>CSS.registerProperty</c>.</summary>
    public Dictionary<string, RegisteredProperty> Registrations { get; } = new(StringComparer.Ordinal);

    /// <summary>Records a registration (Properties and Values API §3.1 step 6) and makes the cascade start again from it.</summary>
    /// <exception cref="DomException"><c>InvalidModificationError</c> when the name is already registered.</exception>
    public void Register(RegisteredProperty property)
    {
        if (!Registrations.TryAdd(property.Name, property))
        {
            throw new RecursiveAI.OneWebRuntime.Dom.DomException("The property is already registered.", "InvalidModificationError");
        }

        _resources++;
        _host.Loop?.NoteWork();
    }

    // ---- links ----

    private void StartLinkLoad(MutableNode link)
    {
        if (link.IsStale || !link.IsConnected || _host.Loop is not { } loop)
        {
            return;
        }

        if (HasRelToken(link.GetAttribute("rel"), "modulepreload"))
        {
            _host.ModulePreload?.Invoke(link);
            return;
        }

        if (HasRelToken(link.GetAttribute("rel"), "preload") || HasRelToken(link.GetAttribute("rel"), "prefetch"))
        {
            StartPreload(link, loop);
        }

        if (!HasStylesheetRel(link.GetAttribute("rel"), out bool alternate) || alternate || !IsStylesheetType(link.GetAttribute("type")))
        {
            return;
        }

        string? url = ResolveUrl(link.GetAttribute("href") ?? string.Empty);
        if (url is null)
        {
            return;
        }

        if (_linkText.ContainsKey(url))
        {
            _dirty = true;
            return;
        }

        ulong key = link.Key;
        if (!_entries.TryGetValue(key, out Entry? e))
        {
            e = new Entry(link) { IsLink = true };
            _entries[key] = e;
        }

        if (e.Loading && e.Url == url)
        {
            return;
        }

        e.Loading = true;
        e.Url = url;
        string integrity = link.GetAttribute("integrity") ?? string.Empty;
        var request = SheetRequest(url, link.GetAttribute("crossorigin"), integrity);
        Task<FetchedText> fetch = ScriptFetcher.FetchTextAsync(_host.Seams.Resolver, request, CancellationToken.None).AsTask();
        fetch.ContinueWith(
            (task, _) => loop.QueueTask(TaskSource.Networking, () => LinkFetched(link, url, task)),
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private readonly HashSet<(ulong Link, string Url)> _preloads = [];

    // HTML §4.6.7 "preload" and "prefetch": the resource is requested and the element told how it went. Pages hang real work on that
    // event (a preload that turns itself into a style sheet in onload), so it fires even though nothing keeps the body.
    private void StartPreload(MutableNode link, HtmlEventLoop loop)
    {
        string destination = (link.GetAttribute("as") ?? string.Empty).ToLowerInvariant();
        ResourceKind? kind = destination switch
        {
            "" or "fetch" or "track" => ResourceKind.Fetch,
            "script" => ResourceKind.Script,
            "style" => ResourceKind.Style,
            "image" => ResourceKind.Image,
            "font" => ResourceKind.Font,
            _ => null,
        };
        string href = link.GetAttribute("href") ?? string.Empty;
        if (kind is not { } wanted || href.Length == 0 || ResolveUrl(href) is not { } url || !_preloads.Add((link.Key, url)))
        {
            return;
        }

        var request = new ResourceRequest(new Uri(url), wanted) { Integrity = link.GetAttribute("integrity") ?? string.Empty };
        ScriptFetcher.FetchTextAsync(_host.Seams.Resolver, request, CancellationToken.None).AsTask().ContinueWith(
            (task, _) => loop.QueueTask(TaskSource.Networking, () =>
            {
                if (!link.IsStale)
                {
                    Fire(link, task.IsCompletedSuccessfully ? "load" : "error");
                }
            }),
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// HTML §4.2.4 "a style sheet that is blocking scripts": a <c>link</c> to a style sheet that is connected, not alternate or disabled, applies to
    /// all media (an empty, <c>all</c> or <c>screen</c> <c>media</c> attribute) and is still being fetched. A parser-inserted script waits for it.
    /// Other media queries are not evaluated here: a link with one does not block (a known difference).
    /// </summary>
    internal bool HasScriptBlockingStyleSheet
    {
        get
        {
            foreach (Entry e in _entries.Values)
            {
                if (e.IsLink && e.Loading && !e.Failed && !e.Node.IsStale && e.Node.IsConnected && !e.Node.HasAttribute("disabled")
                    && (e.Node.GetAttribute("media") ?? string.Empty).Trim().ToLowerInvariant() is "" or "all" or "screen")
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Raised on the event loop after a linked style sheet finished loading or failed (the point where it stops blocking scripts).</summary>
    internal event Action? ScriptBlockingChanged;

    private void LinkFetched(MutableNode link, string url, Task<FetchedText> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            LinkFetchedCore(link, url, task);
            return;
        }

        try
        {
            LinkFetchedCore(link, url, task);
        }
        finally
        {
            ScriptBlockingChanged?.Invoke();
        }
    }

    // HTML "link type stylesheet": the sheet's imports are its critical subresources, so the sheet applies, the element fires
    // load and scripts stop waiting only when they have arrived (or failed) too.
    private void LinkLoaded(MutableNode link, string url, string text)
    {
        try
        {
            if (_entries.TryGetValue(link.Key, out Entry? e) && e.Url == url)
            {
                e.Loading = false;
            }

            if (!link.IsStale)
            {
                _linkText[url] = text;
                _resources++;
                _dirty = true;
                _host.Loop?.NoteWork();
                Fire(link, "load");
            }
        }
        finally
        {
            ScriptBlockingChanged?.Invoke();
        }
    }

    // Fetches every import below a sheet's text that is not at hand yet, then calls `then`. `seen` covers the whole tree of one
    // link, so each sheet is read once however often it is imported.
    private void WhenImportsLoaded(string url, string text, int depth, HashSet<string> seen, Action then)
    {
        if (depth >= MaxImportDepth || !text.Contains("@import", StringComparison.OrdinalIgnoreCase))
        {
            then();
            return;
        }

        var imports = new List<string>();
        foreach (CSSRule r in CSSStyleSheet.CreateOwned(this, null, text, string.Empty, url, null).Store.Items)
        {
            if (r is CSSImportRule rule)
            {
                if (ResolveUrl(rule.Href, url) is { } target && seen.Add(target))
                {
                    imports.Add(target);
                }
            }
            else if (r is not CSSLayerStatementRule)
            {
                break;
            }
        }

        int pending = 1;
        void Done()
        {
            if (--pending == 0)
            {
                then();
            }
        }

        foreach (string target in imports)
        {
            pending++;
            if (_linkText.TryGetValue(target, out string? have))
            {
                WhenImportsLoaded(target, have, depth + 1, seen, Done);
            }
            else if (!FetchImport(target, () =>
            {
                if (_linkText.TryGetValue(target, out string? got))
                {
                    WhenImportsLoaded(target, got, depth + 1, seen, Done);
                }
                else
                {
                    Done();
                }
            }))
            {
                Done();
            }
        }

        Done();
    }

    // Requests an imported sheet, once however many rules ask; `settled` runs on the loop when it has arrived or failed.
    private bool FetchImport(string url, Action settled)
    {
        if (_host.Loop is not { } loop)
        {
            return false;
        }

        if (!_importWaiters.TryGetValue(url, out List<Action>? waiters))
        {
            _importWaiters[url] = waiters = [];
            var request = SheetRequest(url, null, string.Empty);
            Task<FetchedText> fetch = ScriptFetcher.FetchTextAsync(_host.Seams.Resolver, request, CancellationToken.None).AsTask();
            fetch.ContinueWith(
                (task, _) => loop.QueueTask(TaskSource.Networking, () => ImportFetched(url, task)),
                null,
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        waiters.Add(settled);
        return true;
    }

    private void LinkFetchedCore(MutableNode link, string url, Task<FetchedText> task)
    {
        if (task.IsCompletedSuccessfully)
        {
            string text = task.Result.Text;
            WhenImportsLoaded(url, text, 0, new HashSet<string>(StringComparer.Ordinal) { url }, () => LinkLoaded(link, url, text));
            return;
        }

        if (_entries.TryGetValue(link.Key, out Entry? e) && e.Url == url)
        {
            e.Loading = false;
        }

        if (!link.IsStale)
        {
            if (e is not null)
            {
                e.Failed = true;
            }

            Fire(link, "error");
        }
    }

    private void Fire(MutableNode node, string type)
    {
        if (!node.IsStale)
        {
            EventDispatcher.Dispatch(new EventTargetRef(node), new DomEvent(type), _host.Document.EventHooks);
        }
    }

    // ---- @import ----

    /// <summary>How deep imports are followed (and so how many sheets one import chain can make).</summary>
    private const int MaxImportDepth = 8;

    private readonly Dictionary<string, List<Action>> _importWaiters = new(StringComparer.Ordinal);

    /// <summary>
    /// CSSOM §6.4.2 / CSS Cascade §2: fetches the sheet of each top-level <c>@import</c> rule of <paramref name="sheet"/> through the resolver
    /// (as a style request) and gives <c>CSSImportRule.styleSheet</c> its value when it arrives. Rules already loaded, cycles and chains
    /// deeper than <see cref="MaxImportDepth"/> are skipped. The text also goes to the cascade's resolver, which applies the import itself.
    /// </summary>
    private void LoadImports(CSSStyleSheet sheet, int depth, HashSet<string> chain)
    {
        if (depth >= MaxImportDepth)
        {
            return;
        }

        foreach (CSSRule r in sheet.Store.Items)
        {
            if (r is not CSSImportRule rule)
            {
                if (r is CSSLayerStatementRule)
                {
                    continue;
                }

                break;
            }

            if (rule.ImportedSheet is not null)
            {
                continue;
            }

            string? url = ResolveUrl(rule.Href, sheet.HrefCore);
            if (url is null || chain.Contains(url) || string.Equals(url, sheet.HrefCore, StringComparison.Ordinal))
            {
                continue;
            }

            if (_linkText.TryGetValue(url, out string? text))
            {
                Attach(sheet, rule, url, text, depth, chain);
            }
            else
            {
                var inChain = new HashSet<string>(chain, StringComparer.Ordinal);
                FetchImport(url, () =>
                {
                    if (_linkText.TryGetValue(url, out string? got))
                    {
                        Attach(sheet, rule, url, got, depth, inChain);
                    }
                });
            }
        }
    }

    private void ImportFetched(string url, Task<FetchedText> task)
    {
        List<Action>? waiters = _importWaiters.GetValueOrDefault(url);
        _importWaiters.Remove(url);
        if (task.IsCompletedSuccessfully)
        {
            _linkText[url] = task.Result.Text;
            _resources++;
            _dirty = true;
            _host.Loop?.NoteWork();
        }

        if (waiters is not null)
        {
            foreach (Action a in waiters)
            {
                a();
            }
        }
    }

    private void Attach(CSSStyleSheet parent, CSSImportRule rule, string url, string text, int depth, HashSet<string> chain)
    {
        if (rule.ImportedSheet is not null)
        {
            return;
        }

        CSSStyleSheet imported = CSSStyleSheet.CreateOwned(this, null, text, rule.Media.MediaText, url, null);
        imported.ParentSheetCore = parent;
        imported.OwnerRuleCore = rule;
        rule.ImportedSheet = imported;
        var next = new HashSet<string>(chain, StringComparer.Ordinal) { url };
        if (parent.HrefCore is { } p)
        {
            next.Add(p);
        }

        LoadImports(imported, depth + 1, next);
    }

    // ---- the cascade ----

    private DocumentStyles CurrentStyles(out WorkingSnapshot snapshot)
    {
        Sync();
        snapshot = _host.Snapshot();
        MediaFeatures media = Features;
        // Checkedness, values and the other state of form controls are not edits; the cascade reads them from the document's form state (HTML §4.10.5.4).
        FormStateOverrides form = _host.Document.GetFormStateOverrides(snapshot);
        if (_styles is not null && _snapshot is not null && _snapshot.Version == snapshot.Version && _stylesResources == _resources)
        {
            if (!form.Equals(_stylesForm))
            {
                _styles = _styles.WithContext(_styles.Context.WithFormState(form));
                _stylesForm = form;
            }

            if (!ReferenceEquals(_stylesMedia, media) && !_stylesMedia.Equals(media))
            {
                _styles = _styles.WithContext(_styles.Context.WithMedia(media));
                _stylesMedia = media;
            }

            return _styles;
        }

        StyleContext context = StyleContext.Default.WithMedia(media);
        if (Registrations.Count > 0)
        {
            context = context.WithRegisteredProperties(new List<RegisteredProperty>(Registrations.Values));
        }

        if (_styles is not null && _snapshot is not null && _stylesResources == _resources && _stylesMedia.Equals(media))
        {
            try
            {
                DocumentChanges changes = _host.Document.ChangesSince(_snapshot);
                _styles = _styles.Restyle(changes, _snapshot, snapshot).Styles;
                _snapshot = snapshot;
                if (!form.Equals(_stylesForm))
                {
                    _styles = _styles.WithContext(_styles.Context.WithFormState(form));
                    _stylesForm = form;
                }

                return _styles;
            }
            catch (ArgumentException)
            {
                // The change set did not lead from the cached snapshot (journal trimmed): style from scratch below.
            }
        }

        StyleSourceOptions options = _host.Document.CreateStyleSourceOptions(snapshot, new StyleSourceOptions
        {
            BaseUrl = _host.DocumentUrl?.AbsoluteUri,
            Resolver = url => _linkText.TryGetValue(url, out string? t) ? new StylesheetResource(t) : null,
        });
        context = context.WithFormState(form);
        _stylesForm = form;
        _styles = DocumentStyles.Create(snapshot.Document, context, options);
        _snapshot = snapshot;
        _stylesResources = _resources;
        _stylesMedia = media;
        return _styles;
    }

    private static PseudoElementKind? ParsePseudo(string pseudo)
    {
        string p = CssStrings.AsciiLower(pseudo);
        if (p.StartsWith("::", StringComparison.Ordinal))
        {
            p = p[2..];
        }
        else if (p.StartsWith(':'))
        {
            p = p[1..];
            if (p is not ("before" or "after" or "first-line" or "first-letter"))
            {
                return null;
            }
        }

        return p switch
        {
            "before" => PseudoElementKind.Before,
            "after" => PseudoElementKind.After,
            "marker" => PseudoElementKind.Marker,
            "selection" => PseudoElementKind.Selection,
            "placeholder" => PseudoElementKind.Placeholder,
            "first-line" => PseudoElementKind.FirstLine,
            "first-letter" => PseudoElementKind.FirstLetter,
            "file-selector-button" => PseudoElementKind.FileSelectorButton,
            "details-content" => PseudoElementKind.DetailsContent,
            "backdrop" => PseudoElementKind.Backdrop,
            _ => null,
        };
    }

    /// <summary>The computed style of an element (or its pseudo-element) in the latest committed state, or null when it is not in the document or has no such pseudo-element.</summary>
    public ComputedStyle? GetComputedStyle(Element element, string? pseudo)
    {
        MutableNode m = element.MNode;
        if (m.IsStale || !m.IsConnected)
        {
            return null;
        }

        DocumentStyles styles = CurrentStyles(out WorkingSnapshot snap);
        if (!snap.Contains(m))
        {
            return null;
        }

        OneHtmlNode node = snap.ToNode(m);
        if (string.IsNullOrEmpty(pseudo))
        {
            return styles.GetStyle(node);
        }

        return ParsePseudo(pseudo) is { } kind ? styles.GetPseudoStyle(node, kind) : null;
    }

    private static readonly HashSet<string> s_layoutDependent = new(StringComparer.Ordinal)
    {
        "width", "height", "margin-top", "margin-right", "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom",
        "padding-left", "top", "right", "bottom", "left", "block-size", "inline-size", "inset-block-start", "inset-block-end",
        "inset-inline-start", "inset-inline-end", "margin-block-start", "margin-block-end", "margin-inline-start", "margin-inline-end",
        "padding-block-start", "padding-block-end", "padding-inline-start", "padding-inline-end", "transform-origin", "perspective-origin",
    };

    /// <summary>The resolved value of a property (CSSOM §9): from the layout seam for layout-dependent properties, else the computed value; shorthands are rebuilt from their longhands.</summary>
    public string ResolvedValue(Element element, string? pseudo, string name, ComputedStyle style, bool computedOnly = false)
    {
        if (name.StartsWith("--", StringComparison.Ordinal))
        {
            if (style.TryGetCustomProperty(name, out string v))
            {
                return v;
            }

            return string.Empty;
        }

        if (!PropertyTable.TryGet(name, out PropertyInfo? info))
        {
            return string.Empty;
        }

        info = PropertyTable.ResolveAlias(info);
        if (info.Name is "border" or "border-top" or "border-right" or "border-bottom" or "border-left")
        {
            // Width, style and colour of one side, or of all four when they agree; empty when the sides differ (CSSOM §6.7.2 shorthand serialization).
            string[] sides = info.Name == "border" ? ["top", "right", "bottom", "left"] : [info.Name[7..]];
            string? joined = null;
            foreach (string side in sides)
            {
                string one = ResolvedValue(element, pseudo, "border-" + side + "-width", style, computedOnly) + " " + ResolvedValue(element, pseudo, "border-" + side + "-style", style, computedOnly)
                    + " " + ResolvedValue(element, pseudo, "border-" + side + "-color", style, computedOnly);
                if (joined is not null && joined != one)
                {
                    return string.Empty;
                }

                joined = one;
            }

            return joined ?? string.Empty;
        }

        if (info.IsShorthand)
        {
            var block = new DeclarationBlock();
            foreach (string longhand in info.Longhands)
            {
                block.Put(new Declaration(longhand, ResolvedValue(element, pseudo, longhand, style, computedOnly), false));
            }

            return block.GetValue(info.Name);
        }

        // An animation or transition that drives the property decides its value (Web Animations 1 §4.4.18 / CSS Transitions: computed values include the animated ones).
        if (!computedOnly && element.MNode.IsConnected && _host.Services.Provider is IAnimationLayout animated
            && animated.GetAnimatedValue(element.MNode, pseudo, info.Name) is { } driven)
        {
            return driven;
        }

        // computedOnly: the computed value (CSS Typed OM §3.1), which keeps percentages and auto where the resolved value is the used pixels.
        if (!computedOnly && s_layoutDependent.Contains(info.Name)
            && (_host.Seams.ResolvedStyles?.GetResolvedValue(element, pseudo, info.Name) ?? (element.MNode.IsConnected ? _host.Layout?.GetResolvedValue(element.MNode, pseudo, info.Name) : null)) is { } used)
        {
            return used;
        }

        string computed = style.GetComputedValue(info.Name);
        if (info.Name is "border-top-width" or "border-right-width" or "border-bottom-width" or "border-left-width")
        {
            // CSS Backgrounds 3 §4.1: a border with style none or hidden has a computed width of 0; keyword widths are thin 1px, medium 3px, thick 5px.
            string side = info.Name[..^5] + "style";
            string borderStyle = style.GetComputedValue(side).Trim();
            if (borderStyle.Length == 0)
            {
                borderStyle = "none";
            }

            computed = borderStyle is "none" or "hidden" ? "0px" : computed switch { "thin" => "1px", "medium" => "3px", "thick" => "5px", _ => computed };
        }
        if (CssStrings.IsLengthProperty(info.Name))
        {
            double root = 16;
            if (_snapshot is not null && !_snapshot.Document.DocumentElement.IsNull && _styles is not null)
            {
                root = _styles.GetStyle(_snapshot.Document.DocumentElement).FontSizePx;
            }

            MediaFeatures f = Features;
            computed = CssStrings.Normalize(CssStrings.ResolveLengths(computed, style.FontSizePx, root, f.Width, f.Height), zeroToPx: true);
        }

        // CSS Color 4 §15 "serializing <color> values": a computed colour is written in its canonical form (a legacy colour as rgb()/rgba(),
        // however it was written or whatever var() it came from). Only a value that is one colour is rewritten: keywords such as auto, and lists
        // such as box-shadow, stay as the cascade gave them.
        if (!info.IsShorthand && info.Syntax is { } syntax && syntax.Contains("<color>", StringComparison.Ordinal) && computed.Length > 0
            && CssColor.TryParse(computed, out CssColor color) && !color.IsCurrentColor && color.SystemName is null)
        {
            computed = color.ToCss();
        }

        if (!computedOnly && computed.Equals("currentcolor", StringComparison.OrdinalIgnoreCase) && info.Name != "color")
        {
            // CSS Color 4 §9.2: currentcolor computes to itself but resolves, for getComputedStyle, to the used colour.
            return ResolvedValue(element, pseudo, "color", style);
        }

        return computed;
    }

    // ---- media queries ----

    private void OnMediaChanged()
    {
        // The next rendering update evaluates the lists; computed styles pick the new features up on their next read.
        _host.Loop?.NoteWork();
    }

    /// <summary><c>matchMedia</c> (CSSOM View §4.2): a list whose state is tracked until the document goes away.</summary>
    public MediaQueryList MatchMedia(string query)
    {
        var list = MediaQueryList.Create(this, query);
        _lists.Add(new WeakReference<MediaQueryList>(list));
        if (!_mediaStepRegistered && _host.Loop is { } loop)
        {
            _mediaStepRegistered = true;
            loop.AddRenderingStep(new MediaStep(this));
        }

        return list;
    }

    /// <summary>HTML "evaluate media queries and report changes": fires <c>change</c> at each list whose result differs from the last one reported.</summary>
    public void EvaluateMediaQueries()
    {
        var changed = new List<MediaQueryList>();
        for (int i = _lists.Count - 1; i >= 0; i--)
        {
            if (!_lists[i].TryGetTarget(out MediaQueryList? l))
            {
                _lists.RemoveAt(i);
            }
        }

        foreach (WeakReference<MediaQueryList> w in _lists)
        {
            if (w.TryGetTarget(out MediaQueryList? l) && l.Update())
            {
                changed.Add(l);
            }
        }

        foreach (MediaQueryList l in changed)
        {
            l.FireChange();
        }
    }

    private sealed class MediaStep(StyleHost owner) : IRenderingStep
    {
        public RenderingStepKind Kind => RenderingStepKind.MediaQueries;

        public void Run(double timestamp) => owner.EvaluateMediaQueries();
    }
}
