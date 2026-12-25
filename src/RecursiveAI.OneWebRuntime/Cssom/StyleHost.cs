using System.Linq;
using System;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using OneHtmlMediaQueryList = RecursiveAI.OneHtml.Css.MediaQueryList;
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
/// the styles <c>getComputedStyle</c> reads (the renderer's when the document's layout hands them out, else OneHtml's
/// <see cref="DocumentStyles"/> over the latest committed snapshot) and the media environment <c>matchMedia</c> reads.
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
internal sealed partial class StyleHost : MutationHooks, IDisposable
{
    private sealed class Entry(MutableNode node)
    {
        public MutableNode Node { get; } = node;

        public bool IsLink { get; set; }

        public string? Text { get; set; }

        public string Media { get; set; } = string.Empty;

        public string? Url { get; set; }

        public bool Failed { get; set; }

        /// <summary>The address this link last asked for, so that it gets one event for it.</summary>
        public string? Obtained { get; set; }

        /// <summary>The disabled content attribute as last seen; the sheet's flag follows it only when the attribute changes.</summary>
        public bool AttributeDisabled { get; set; }

        /// <summary>The text a CSSOM edit gave a style element's sheet, or null while the sheet is as parsed.</summary>
        public string? Edit { get; set; }

        /// <summary>The disabled flag last handed to OneHtml through the element's own sheet.</summary>
        // What this host set as the element's own sheet, and the text it was made of.
        public ElementSheet? Own { get; set; }

        public string? OwnText { get; set; }

        public bool Loading { get; set; }

        // The fetch a link is waiting for and its address; the answer of any other fetch of the element is out of date.
        public Task<FetchedText>? Pending { get; set; }

        public string? PendingUrl { get; set; }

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
    // style and link elements whose loads do not hold scripts back (HTML "contributes a script-blocking style sheet"): script put them
    // in or repointed them, or they were disabled or for other media when the parser created them.
    private readonly HashSet<ulong> _nonBlocking = [];
    // A style element may have gained an @import rule since the sheets were last brought in line with the tree.
    private bool _newImports;
    private Action? _whenNothingDelaysLoad;
    // Registered custom properties are part of the cascade's context: a new one starts it again.
    private int _stylesRegistrations;
    // Links inserted or repointed whose load has not been started yet.
    private readonly List<MutableNode> _unstarted = [];
    // The styles computed here, for a document whose layout hands out none.
    private WorkingSnapshot? _snapshot;
    private DocumentStyles? _styles;
    // The styles the last computed style was read from, whoever computed them.
    private DocumentStyles? _read;
    private MediaFeatures _stylesMedia = MediaFeatures.Default;
    private FormStateOverrides _stylesForm = FormStateOverrides.Empty;
    private bool _mediaStepRegistered;

    public StyleHost(DomHost host)
    {
        _host = host;
        _registrations.Add(host.Document.AddMutationHooks(this, "style"));
        _registrations.Add(host.Document.AddMutationHooks(this, "link"));
        _registrations.Add(host.Document.AddMutationHooks(this, "style", ElementNamespace.Svg));
        if (!host.IsUnshown)
        {
            host.Seams.Media.Changed += OnMediaChanged;
        }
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
        if (inserted.LocalName is "style" or "link")
        {
            // Inside a parser call, and outside the scripts it runs, the parser is what inserts.
            if (_host.Scripting?.Scripts is { ParserDepth: 0 } || inserted.HasAttribute("disabled") || !MediaMatches(inserted))
            {
                _nonBlocking.Add(inserted.Key);
            }

            NoteImports(inserted);
        }

        if (inserted.IsConnected && inserted.LocalName == "link")
        {
            // HTML "link types" / stylesheet: fetching starts when the element becomes connected.
            if (_entries.TryGetValue(inserted.Key, out Entry? before))
            {
                before.Obtained = null;
            }

            NoteLink(inserted);
        }
    }

    public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
    {
        _dirty = true;
        // A sheet that leaves the document no longer holds back what waits for it; told once it has left.
        if (_entries.TryGetValue(removed.Key, out Entry? e) && (e.IsLink ? e.Loading : _importWaiters.Count > 0))
        {
            QueueBlockingChanged();
        }
    }

    public override void ChildrenChangedSteps(MutableNode parent)
    {
        _dirty = true;
        NoteImports(parent);
    }

    private void NoteImports(MutableNode element)
    {
        // @import comes before every rule, so the first text holds it; joining them all at each append would cost the square of their number.
        if (element.Kind == NodeKind.Element && element.LocalName == "style" && !element.FirstChild.IsNull
            && element.FirstChild.TextContent.Contains("@import", StringComparison.OrdinalIgnoreCase))
        {
            _newImports = true;
        }
    }

    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        _dirty = true;
        // A link that script points somewhere else no longer holds scripts back.
        if (localName == "href" && element.LocalName == "link" && _host.Scripting?.Scripts is { ParserDepth: 0 })
        {
            _nonBlocking.Add(element.Key);
        }

        // HTML, when to fetch a stylesheet link. A disabled link is not fetched, and disabling one gives up the fetch under way.
        if (element.LocalName == "link" && element.IsConnected && localName is "href" or "rel" or "type" or "disabled")
        {
            NoteLink(element);
        }

        // Scripts do not wait for a sheet whose media no longer match (HTML lets a browser give up on a sheet at any time).
        if (localName == "media" && _entries.TryGetValue(element.Key, out Entry? e) && e.Loading)
        {
            QueueBlockingChanged();
        }
    }

    // In a task of its own: these changes come from the middle of an edit or of a look at what is still loading.
    private void QueueBlockingChanged() => _host.Loop?.QueueTask(TaskSource.Networking, BlockingChanged);

    // The element no longer asks for the sheet it is waiting for: nothing waits for it, and its answer is dropped.
    private void GiveUp(MutableNode link)
    {
        if (_entries.TryGetValue(link.Key, out Entry? e) && e.Loading)
        {
            StopWaiting(e);
            // Asking for the same address again is a new request, with an event of its own.
            e.Obtained = null;
        }
    }

    private void StopWaiting(Entry e)
    {
        if (e.Loading)
        {
            e.Loading = false;
            e.Pending = null;
            e.PendingUrl = null;
            QueueBlockingChanged();
        }
    }

    /// <summary>
    /// Starts the loads of links inserted or repointed since the last call. A microtask does this; a layout query does it sooner, so
    /// that the renderer finds such a link already held back and does not fetch the sheet itself.
    /// </summary>
    internal void StartPendingLinks()
    {
        if (_unstarted.Count == 0 || _host.Loop is null)
        {
            return;
        }

        MutableNode[] links = [.. _unstarted];
        _unstarted.Clear();
        foreach (MutableNode link in links)
        {
            StartLinkLoad(link);
        }
    }

    private void NoteLink(MutableNode link)
    {
        if (_host.Loop is { } loop)
        {
            _unstarted.Add(link);
            loop.QueueMicrotask(StartPendingLinks);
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
    private ResourceRequest SheetRequest(string url, string? crossOrigin, string integrity, string? referrerPolicy = null, string? nonce = null) => new(new Uri(url), ResourceKind.Style)
    {
        Nonce = nonce,
        ReferrerPolicy = referrerPolicy,
        Integrity = integrity,
        Mode = crossOrigin is null ? "no-cors" : "cors",
        Credentials = crossOrigin is null || crossOrigin.Equals("use-credentials", StringComparison.OrdinalIgnoreCase) ? "include" : "same-origin",
        InitiatorOrigin = _host.InitiatorOrigin,
    };

    /// <summary>
    /// For a renderer that reads a sheet by its address: true when this host fetches it, with its text once it is there. While it is on
    /// its way, or when a link's fetch failed, the answer is true and no text: the renderer must not fetch or apply it on its own.
    /// </summary>
    internal bool TryGetSheet(string url, out string? text)
    {
        if (_linkText.TryGetValue(url, out text) || _importWaiters.ContainsKey(url))
        {
            return true;
        }

        foreach (Entry e in _entries.Values)
        {
            if (e.IsLink && (e.Loading || e.Failed) && e.Url == url)
            {
                return true;
            }
        }

        return false;
    }

    // The encoding a fetched sheet was read in, for a host that reads the same address's bytes itself.
    internal string? SheetEncoding(string url) => _sheetEncodings.GetValueOrDefault(url);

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
            // An element's address takes the document's encoding; a URL inside a sheet is UTF-8.
            Uri uri = b is null ? new Uri(href, UriKind.Absolute)
                : baseUrl is null && Html.UrlResolution.TryResolve(b, href, _host.DocumentObject.UrlEncoding, out Uri? resolved) ? resolved
                : new Uri(b, href);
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
                Drop(_entries[k]);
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
            e.Edit = null;
        }
    }

    // The element has no sheet any more.
    private static void Drop(Entry e)
    {
        Release(e);
        Publish(e, null, null);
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

                // An SVG style element styles the page like an HTML one, and is held to the same policy.
                if ((n.Namespace == ElementNamespace.Html && n.LocalName is "style" or "link") || (n.Namespace == ElementNamespace.Svg && n.LocalName == "style"))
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
                Drop(e);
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
                    // A change of the media attribute keeps what script did to the rules.
                    string? edit = e.Sheet is not null && e.Text == text ? e.Edit : null;
                    Release(e);
                    e.Text = text;
                    e.Media = media;
                    e.Edit = edit;
                    e.Sheet = CSSStyleSheet.CreateOwned(this, owner, edit ?? text, media, url, n.GetAttribute("title"));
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
                Drop(e);
                return;
            }

            string text = n.TextContent;
            if (e.Sheet is null || e.Text != text || e.Media != media)
            {
                Release(e);
                e.Text = text;
                e.Media = media;
                // A policy that refuses the element leaves it with an empty sheet, which also stands in for the element's text in the cascade.
                bool allowed = _host.Scripting?.Csp.AllowsInline(Csp.InlineKind.Style, text, CspNonce.Of(_host, n), n) ?? true;
                e.Sheet = CSSStyleSheet.CreateOwned(this, owner, allowed ? text : string.Empty, media, null, n.GetAttribute("title"));
                e.Edit = allowed ? null : string.Empty;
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
            }

            list.Add(e.Sheet);
        }

        PublishState(e);
    }

    /// <summary>The sheet of a <c>style</c> or <c>link</c> element, or null (<c>sheet</c> of <c>LinkStyle</c>).</summary>
    public CSSStyleSheet? SheetOf(MutableNode element)
    {
        // A link made or repointed by the running script has started by the time anyone asks what it holds.
        StartPendingLinks();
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
            if (e.IsLink ? e.Url is not null : !string.Equals(e.Edit ?? e.Text, text, StringComparison.Ordinal))
            {
                e.Edit = text;
                _host.Loop?.NoteWork();
            }

            PublishState(e);
            return;
        }

        if (sheet.OwnerRuleCore is not null && sheet.HrefCore is { } importedUrl)
        {
            // An imported sheet was edited: the cascade's resolver serves the new text for its URL.
            _linkText[importedUrl] = sheet.Serialize();
            _host.Loop?.NoteWork();
            LoadImports(sheet, 0, []);
            ImportsChanged();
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

    // What the cascade and the renderer are told about a style or link element beyond its markup.
    private static void PublishState(Entry e)
    {
        // The disabled attribute speaks for itself; only a disabled flag that script set on the sheet needs telling.
        bool disabled = e.Sheet?.DisabledCore == true && !e.Node.IsStale && !e.Node.HasAttribute("disabled");
        if (!e.IsLink)
        {
            Publish(e, e.Edit, disabled ? s_disabled : null);
        }
        else if (e.Sheet is not null)
        {
            // The sheet that arrived: the cascade parses it as one more sheet, with no resolver call.
            Publish(e, e.Edit ?? e.Text, disabled ? s_disabled : s_enabled);
        }
        else
        {
            // Nothing applies while the sheet is on its way, or when its load was refused or failed: the renderer must not read for itself
            // what the checks here (integrity, CORS, nosniff, policy) turned away. With no load of ours, it resolves the link itself.
            Publish(e, null, (e.Loading || e.Failed) && e.Url is not null ? s_disabled : null);
        }
    }

    private static readonly ElementSheet s_enabled = new(null);
    private static readonly ElementSheet s_disabled = new(null, disabled: true);

    // Sets the element's own sheet (CSSOM §6.1), leaving its text and attributes alone. state is null for the element as written, else
    // says whether the sheet is disabled. The same text and state give the same object, so nothing is reported as changed.
    private static void Publish(Entry e, string? text, ElementSheet? state)
    {
        MutableNode node = e.Node;
        if (node.IsStale)
        {
            return;
        }

        ElementSheet? own = text is null
            ? state
            : e.Own is { Resource: not null } made && ReferenceEquals(e.OwnText, text) && made.Disabled == (state?.Disabled ?? false)
                ? made
                : new ElementSheet(new StylesheetResource(text), state?.Disabled ?? false);
        e.Own = own;
        e.OwnText = text;
        if (!ReferenceEquals(node.OwnSheet, own))
        {
            Node.Run(() => node.OwnSheet = own);
        }
    }

    // An imported sheet arrived or changed: no node did, so the sheets that import are told to the cascade anew.
    private void ImportsChanged()
    {
        foreach (Entry e in _entries.Values)
        {
            MutableNode node = e.Node;
            if (node.IsStale || e.Sheet is null || !e.Sheet.MayImport || !e.Sheet.Store.Items.Any(r => r is CSSImportRule))
            {
                continue;
            }

            ElementSheet? now = node.OwnSheet;
            var again = new ElementSheet(now?.Resource, now?.Disabled ?? false);
            e.Own = again;
            Node.Run(() => node.OwnSheet = again);
        }
    }

    // ---- adopted style sheets ----

    // A node is about to be released. The mutable layer keeps the adopted and element sheets by node and does not drop them with it.
    internal void Forget(MutableNode node)
    {
        ulong key = node.Key;
        if (_adopted.Remove(key, out AdoptedList? list))
        {
            list.Clear();
        }

        if (_entries.Remove(key, out Entry? entry))
        {
            Drop(entry);
        }

        _motion.Remove(key);
        _hidden.Remove(key);
        _nonBlocking.Remove(key);
        if (node.Kind == NodeKind.Element && node.LocalName == "link")
        {
            _preloads.RemoveWhere(p => p.Link == key);
        }
    }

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

        (_host.CreatedLayout as IStyleLayout)?.SetRegisteredProperties(new List<RegisteredProperty>(Registrations.Values));
        _host.Loop?.NoteWork();
    }

    // ---- links ----

    private void StartLinkLoad(MutableNode link)
    {
        if (link.IsStale || !link.IsConnected || _host.IsUnshown || _host.Loop is not { } loop)
        {
            return;
        }

        LoadLink(link, loop);

        // The sheet the link has now, or none while it loads, goes to the cascade without waiting for a style read.
        UpdateEntry(link, [], []);
    }

    private void LoadLink(MutableNode link, HtmlEventLoop loop)
    {

        if (HasRelToken(link.GetAttribute("rel"), "modulepreload"))
        {
            GiveUp(link);
            _host.ModulePreload?.Invoke(link);
            return;
        }

        if (HasRelToken(link.GetAttribute("rel"), "preload") || HasRelToken(link.GetAttribute("rel"), "prefetch"))
        {
            StartPreload(link, loop);
        }

        if (!HasStylesheetRel(link.GetAttribute("rel"), out bool alternate) || alternate || !IsStylesheetType(link.GetAttribute("type")))
        {
            GiveUp(link);
            return;
        }

        string? url = ResolveUrl(link.GetAttribute("href") ?? string.Empty);
        if (url is null || link.HasAttribute("disabled"))
        {
            GiveUp(link);
            return;
        }

        ulong key = link.Key;
        if (!_entries.TryGetValue(key, out Entry? e))
        {
            e = new Entry(link) { IsLink = true };
            _entries[key] = e;
        }

        // Its own request for this address is still out.
        if (e.Loading && e.PendingUrl == url)
        {
            // Moving the element forgot which address it asked for; without it a later look would load it a second time.
            e.Obtained = url;
            return;
        }

        bool asked = e.Obtained == url;
        e.Obtained = url;
        if (_linkText.ContainsKey(url))
        {
            StopWaiting(e);
            _dirty = true;
            if (!asked)
            {
                // The text is kept from an earlier link; this one still gets its event, in a task of its own.
                loop.QueueTask(TaskSource.Networking, () =>
                {
                    if (!link.IsStale && link.IsConnected && ResolveUrl(link.GetAttribute("href") ?? string.Empty) == url)
                    {
                        Fire(link, "load");
                    }
                });
            }

            return;
        }

        if (e.Url != url)
        {
            Release(e);
        }

        e.Loading = true;
        e.Failed = false;
        e.Url = url;
        string integrity = link.GetAttribute("integrity") ?? string.Empty;
        var request = SheetRequest(url, link.GetAttribute("crossorigin"), integrity, LinkReferrerPolicy(link), CspNonce.Of(_host, link));
        Task<FetchedText> fetch;
        if (_preloadedSheets.Remove((url, link.GetAttribute("crossorigin"), integrity), out FetchedText? preloaded))
        {
            // Browsers apply a preloaded sheet as soon as a link asks for it, so a style read right after sees it; the event
            // still comes in a task of its own.
            fetch = Task.FromResult(preloaded);
            _linkText[url] = preloaded.Text;
            NoteOrigin(url, preloaded);
            _dirty = true;
        }
        else
        {
            fetch = Fetched(request, _host.DocumentObject.EncodingName);
        }

        e.Pending = fetch;
        e.PendingUrl = url;

        // The load ends in an event at the element, which may be in no tree and in no script's hands by then.
        Node held = _host.Wrap(link)!;
        fetch.ContinueWith(
            (task, _) => loop.QueueTask(TaskSource.Networking, () =>
            {
                LinkFetched(link, url, task);
                GC.KeepAlive(held);
            }),
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static string? LinkReferrerPolicy(MutableNode link) =>
        (link.GetAttribute("rel") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("noreferrer", StringComparer.OrdinalIgnoreCase)
            ? "no-referrer"
            : Fetch.Referrers.Token(link.GetAttribute("referrerpolicy"));

    private readonly HashSet<(ulong Link, string Url)> _preloads = [];

    // Style sheets fetched by a preload and not yet taken by a link (HTML "consume a preloaded resource": same address, CORS
    // setting and integrity metadata, once).
    private readonly Dictionary<(string Url, string? CrossOrigin, string Integrity), FetchedText> _preloadedSheets = [];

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

        string? crossOrigin = link.GetAttribute("crossorigin");
        var request = new ResourceRequest(new Uri(url), wanted)
        {
            Destination = destination == "fetch" ? string.Empty : destination,
            InitiatorType = "link",
            Integrity = link.GetAttribute("integrity") ?? string.Empty,
            ReferrerPolicy = LinkReferrerPolicy(link),
            Nonce = CspNonce.Of(_host, link),
            ParserInserted = true,
            Mode = crossOrigin is null && wanted != ResourceKind.Font ? "no-cors" : "cors",
            Credentials = crossOrigin is null && wanted != ResourceKind.Font || string.Equals(crossOrigin, "use-credentials", StringComparison.OrdinalIgnoreCase) ? "include" : "same-origin",
        };
        Hosting.ScriptingContext? scripting = _host.Scripting;
        string integrity = request.Integrity;
        Node held = _host.Wrap(link)!;
        Fetched(request, wanted == ResourceKind.Style ? _host.DocumentObject.EncodingName : null).ContinueWith(
            (task, _) =>
            {
                if (wanted == ResourceKind.Script && task.IsCompletedSuccessfully)
                {
                    // Parsed ahead of the script element that names it; a module preload goes through the module map instead.
                    scripting?.PreparedScripts?.Load(request.Url.AbsoluteUri, task.Result.Text, isModule: false);
                }
                loop.QueueTask(TaskSource.Networking, () =>
                {
                    if (wanted == ResourceKind.Style && task.IsCompletedSuccessfully)
                    {
                        _preloadedSheets[(url, crossOrigin, integrity)] = task.Result;
                    }
                    if (!link.IsStale)
                    {
                        Fire(link, task.IsCompletedSuccessfully ? "load" : "error");
                    }
                    GC.KeepAlive(held);
                });
            },
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// A style sheet that holds rendering back: a <c>link</c> that is connected, not alternate or disabled, has an empty, <c>all</c> or
    /// <c>screen</c> <c>media</c> attribute and is still being fetched.
    /// </summary>
    internal bool HasRenderBlockingStyleSheet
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

    /// <summary>
    /// HTML §4.2.7 "a style sheet that is blocking scripts": the parser made a <c>link</c> or a <c>style</c> element with an <c>@import</c>
    /// whose sheets are still on their way, its media match, and it is connected and not disabled.
    /// </summary>
    internal bool HasScriptBlockingStyleSheet
    {
        get
        {
            DiscoverLoads();
            foreach (Entry e in _entries.Values)
            {
                if (IsLoading(e) && !e.Node.HasAttribute("disabled") && !_nonBlocking.Contains(e.Node.Key) && MediaMatches(e.Node))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>True while a style sheet or one it imports is on its way: the document's <c>load</c> event waits, whatever the media.</summary>
    internal bool HasLoadDelayingStyleSheet
    {
        get
        {
            DiscoverLoads();
            foreach (Entry e in _entries.Values)
            {
                if (IsLoading(e))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Runs <paramref name="then"/> once, when no style sheet delays the <c>load</c> event; one caller at a time.</summary>
    internal void WhenNoLoadDelayingStyleSheet(Action then) => _whenNothingDelaysLoad = then;

    // Links and imports that the running script or the parser added have started by the time anyone asks what is on its way.
    private void DiscoverLoads()
    {
        StartPendingLinks();
        if (_newImports)
        {
            _newImports = false;
            Sync();
        }
    }

    private bool IsLoading(Entry e) => (e.IsLink ? e.Loading && !e.Failed : e.Sheet is not null && _importWaiters.Count > 0 && ImportsPending(e.Sheet, 0))
        && !e.Node.IsStale && e.Node.IsConnected;

    private bool ImportsPending(CSSStyleSheet sheet, int depth)
    {
        if (depth >= MaxImportDepth || !sheet.MayImport)
        {
            return false;
        }

        foreach (CSSRule r in sheet.Store.Items)
        {
            if (r is CSSImportRule rule
                && (rule.ImportedSheet is { } imported ? ImportsPending(imported, depth + 1)
                    : ResolveUrl(rule.Href, sheet.HrefCore) is { } url && _importWaiters.ContainsKey(url)))
            {
                return true;
            }
        }

        return false;
    }

    private bool MediaMatches(MutableNode element) =>
        element.GetAttribute("media") is not { Length: > 0 } media || OneHtmlMediaQueryList.Parse(media).Matches(Features);

    /// <summary>Raised on the event loop when a style sheet finished loading or failed, or left the document while on its way.</summary>
    internal event Action? ScriptBlockingChanged;

    private void BlockingChanged()
    {
        ScriptBlockingChanged?.Invoke();
        if (_whenNothingDelaysLoad is { } then && !HasLoadDelayingStyleSheet)
        {
            _whenNothingDelaysLoad = null;
            then();
        }
    }

    private Task<FetchedText> Fetched(ResourceRequest request, string? environment = null) => _host.Scripting?.PolicyRefuses(request) == true
        ? Task.FromException<FetchedText>(new ResourceResolverException("Content Security Policy does not allow the style sheet."))
        : ScriptFetcher.FetchTextAsync(_host.Seams.Resolver, request, environment, CancellationToken.None, styleSheet: environment is not null).AsTask();

    private void LinkFetched(MutableNode link, string url, Task<FetchedText> task)
    {
        try
        {
            LinkFetchedCore(link, url, task);
        }
        finally
        {
            BlockingChanged();
        }
    }

    private void LinkFetchedCore(MutableNode link, string url, Task<FetchedText> task)
    {
        _entries.TryGetValue(link.Key, out Entry? e);
        // HTML, process the linked resource: nothing comes of an answer once the element has given the fetch up or asked again.
        if (e is not null && !ReferenceEquals(e.Pending, task))
        {
            return;
        }

        if (link.IsStale)
        {
            if (e is not null)
            {
                e.Loading = false;
            }

            return;
        }

        if (task.IsCompletedSuccessfully)
        {
            _linkText[url] = task.Result.Text;
            NoteOrigin(url, task.Result);
            _dirty = true;
            _host.Loop?.NoteWork();
            // HTML §4.6.7 "stylesheet": the sheets it imports are critical subresources, so the link is loaded (and stops
            // blocking scripts) only when they have arrived.
            Sync();
            if (!ImportsOutstanding())
            {
                Loaded();
            }
            else
            {
                Node waiting = _host.Wrap(link)!;
                _afterImports.Add((ImportsOutstanding, () =>
                {
                    GC.KeepAlive(waiting);
                    if (e is null || ReferenceEquals(e.Pending, task))
                    {
                        Loaded();
                        BlockingChanged();
                    }
                }
                ));
            }
        }
        else
        {
            if (e is not null)
            {
                e.Loading = false;
                e.Failed = true;
                _dirty = true;
                Sync();
            }

            Fire(link, "error");
        }

        // The imports of this link's own sheet, not those other sheets of the document wait for.
        bool ImportsOutstanding() => e?.Sheet is { } sheet && ImportsPending(sheet, 0);

        void Loaded()
        {
            if (e is not null)
            {
                e.Loading = false;
            }

            Fire(link, "load");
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
    private readonly List<(Func<bool> Outstanding, Action Done)> _afterImports = [];

    /// <summary>
    /// CSSOM §6.4.2 / CSS Cascade §2: fetches the sheet of each top-level <c>@import</c> rule of <paramref name="sheet"/> through the resolver
    /// (as a style request) and gives <c>CSSImportRule.styleSheet</c> its value when it arrives. Rules already loaded, cycles and chains
    /// deeper than <see cref="MaxImportDepth"/> are skipped. The text also goes to the cascade's resolver, which applies the import itself.
    /// </summary>
    private void LoadImports(CSSStyleSheet sheet, int depth, HashSet<string> chain)
    {
        if (depth >= MaxImportDepth || !sheet.MayImport)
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
            else if (!_host.IsUnshown && _host.Loop is { } loop)
            {
                if (!_importWaiters.TryGetValue(url, out List<Action>? waiters))
                {
                    _importWaiters[url] = waiters = [];
                    var request = SheetRequest(url, null, string.Empty);
                    Task<FetchedText> fetch = Fetched(request, _sheetEncodings.GetValueOrDefault(sheet.HrefCore ?? string.Empty) ?? _host.DocumentObject.EncodingName);
                    fetch.ContinueWith(
                        (task, _) => loop.QueueTask(TaskSource.Networking, () => ImportFetched(url, task)),
                        null,
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }

                var inChain = new HashSet<string>(chain, StringComparer.Ordinal);
                waiters.Add(() => Attach(sheet, rule, url, _linkText[url], depth, inChain));
            }
        }
    }

    // Sheets fetched cross-origin without CORS: they style the page, and script may not read their rules (CSSOM "origin-clean flag").
    private readonly HashSet<string> _opaqueSheets = new(StringComparer.Ordinal);

    // The encoding each fetched sheet was read in.
    private readonly Dictionary<string, string> _sheetEncodings = new(StringComparer.Ordinal);

    internal bool IsOpaqueSheet(string url) => _opaqueSheets.Contains(url);

    private void NoteOrigin(string url, FetchedText fetched)
    {
        if (fetched.Encoding is { } encoding)
        {
            _sheetEncodings[url] = encoding;
        }

        if (fetched.Opaque)
        {
            _opaqueSheets.Add(url);
        }
        else
        {
            _opaqueSheets.Remove(url);
        }
    }

    private void ImportFetched(string url, Task<FetchedText> task)
    {
        List<Action>? waiters = _importWaiters.GetValueOrDefault(url);
        _importWaiters.Remove(url);
        if (!task.IsCompletedSuccessfully)
        {
            ImportsSettled();
            BlockingChanged();
            return;
        }

        _linkText[url] = task.Result.Text;
        NoteOrigin(url, task.Result);
        _dirty = true;
        _host.Loop?.NoteWork();
        if (waiters is not null)
        {
            foreach (Action a in waiters)
            {
                a();
            }
        }

        ImportsChanged();

        ImportsSettled();
        BlockingChanged();
    }

    // Each link waiting for its imports is told once none of its own is on its way.
    private void ImportsSettled()
    {
        List<(Func<bool> Outstanding, Action Done)> ready = _afterImports.FindAll(static w => !w.Outstanding());
        _afterImports.RemoveAll(ready.Contains);
        foreach ((_, Action done) in ready)
        {
            done();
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

    /// <summary>How many times this host has styled the document itself, in whole or in part.</summary>
    internal int OwnStylePasses { get; private set; }

    // Set by the first read that asks for this host's own styles: they are then kept, so that later ones only restyle what changed.
    private bool _keepsOwnStyles;

    // The styles to read element from: those of the layout that renders the document, else (or with own) this host's own.
    private bool TryCurrentStyles(MutableNode element, bool own, [NotNullWhen(true)] out DocumentStyles? styles, out OneHtmlNode node)
    {
        // Sheets as script left them, and links held back before the renderer would fetch them itself.
        StartPendingLinks();
        Sync();
        _keepsOwnStyles |= own;
        if (!own && StyleLayout() is { } layout && layout.TryGetStyles(element, out styles, out node))
        {
            if (!_keepsOwnStyles)
            {
                _styles = null;
                _snapshot = null;
            }

            return true;
        }

        DocumentStyles current = CurrentStyles(out WorkingSnapshot snapshot);
        bool contained = snapshot.Contains(element);
        styles = contained ? current : null;
        node = contained ? snapshot.ToNode(element) : default;
        return contained;
    }

    private IStyleLayout? StyleLayout()
    {
        try
        {
            return _host.Layout as IStyleLayout;
        }
        catch (InvalidOperationException)
        {
            // The host has not made its page yet.
            return null;
        }
    }

    /// <summary>
    /// True when the renderer must be asked about <paramref name="name"/> of <paramref name="element"/>, because the kept styles hold
    /// no animated values: the element or one it inherits from declares an animation, or a transition that reaches the property
    /// (the renderer starts it when it lays out), or script animates it.
    /// </summary>
    internal bool MayBeAnimated(IStyleLayout layout, MutableNode element, string? pseudo, ComputedStyle style, string name)
    {
        if (_read is null)
        {
            return true;
        }

        if (!string.IsNullOrEmpty(pseudo) && Reaches(Motion(style), name))
        {
            return true;
        }

        WorkingSnapshot snapshot = _host.Snapshot();
        if (!ReferenceEquals(snapshot.Document, _read.Document))
        {
            return true;
        }

        Forget(_read);
        // Script can animate an element with no change to the styles: what was learnt before that does not hold.
        if (_scriptAnimations != layout.ScriptAnimatedCount)
        {
            _scriptAnimations = layout.ScriptAnimatedCount;
            _motion.Clear();
        }

        return Reaches(InheritedMotion(layout, element, snapshot), name);
    }

    // What was learnt of each element from one set of styles: every read asks, so the answers are kept.
    private DocumentStyles? _known;
    private int _scriptAnimations;
    private readonly Dictionary<ulong, string> _motion = [];
    private readonly Dictionary<ulong, bool> _hidden = [];

    private void Forget(DocumentStyles styles)
    {
        if (!ReferenceEquals(_known, styles))
        {
            _known = styles;
            _motion.Clear();
            _hidden.Clear();
        }
    }

    // The element at or around a node: a shadow root stands for its host.
    private static MutableNode ElementAt(MutableNode n)
    {
        while (!n.IsNull && n.Kind != NodeKind.Element)
        {
            n = n.Kind == NodeKind.Document ? default : n.Host;
        }

        return n;
    }

    // The transition-property names of the element and those it inherits from, "*" for an animation, or nothing.
    // A page chooses how deeply it nests, so the walk up is a loop and not a recursion.
    private string InheritedMotion(IStyleLayout layout, MutableNode n, WorkingSnapshot snapshot)
    {
        var unknown = new Stack<(ulong Key, string Own)>();
        string motion = string.Empty;
        for (n = ElementAt(n); !n.IsNull; n = ElementAt(n.Parent))
        {
            if (_motion.TryGetValue(n.Key, out string? known))
            {
                motion = known;
                break;
            }

            unknown.Push((n.Key, layout.HasScriptAnimation(n) ? "*" : Motion(_known!.GetStyle(snapshot.ToNode(n)))));
        }

        while (unknown.TryPop(out (ulong Key, string Own) element))
        {
            motion = element.Own.Length == 0 ? motion : motion.Length == 0 ? element.Own : element.Own + "," + motion;
            _motion[element.Key] = motion;
        }

        return motion;
    }

    private static string Motion(ComputedStyle style)
    {
        // An animation reaches any property. So does a size query container: what applies below it depends on layout.
        if (style.GetComputedValue("animation-name") is not ("none" or "") || style.GetComputedValue("container-type") is not ("normal" or ""))
        {
            return "*";
        }

        return MayHaveTime(style, "transition-duration") || MayHaveTime(style, "transition-delay")
            ? style.GetComputedValue("transition-property") is var names && names != "none" ? names : string.Empty
            : string.Empty;
    }

    // Whether a transition of one of the names can change what the property computes to.
    private static bool Reaches(string motion, string name)
    {
        foreach (System.Range range in motion.AsSpan().Split(','))
        {
            string moved = motion[range].Trim();
            // Custom properties and the font size reach anything that uses them; logical names depend on the writing mode.
            if (moved.Length > 0 && (moved == name || moved is "*" or "all" or "font" or "font-size"
                || moved.StartsWith("--", StringComparison.Ordinal)
                || moved.Contains("-inline", StringComparison.Ordinal) || moved.Contains("-block", StringComparison.Ordinal)
                // currentcolor is in shadows and the like too.
                || (moved == "color" && (name.EndsWith("color", StringComparison.Ordinal) || name.EndsWith("shadow", StringComparison.Ordinal) || name is "fill" or "stroke"))
                || (PropertyTable.TryGet(moved, out PropertyInfo? info) && info.IsShorthand && Array.IndexOf(info.Longhands, name) >= 0)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the element or one around it is <c>display: none</c>, as far as the tree (not its slots) says.</summary>
    internal bool IsInHiddenTree(MutableNode element)
    {
        if (_read is null)
        {
            return false;
        }

        WorkingSnapshot snapshot = _host.Snapshot();
        if (!ReferenceEquals(snapshot.Document, _read.Document))
        {
            return false;
        }

        Forget(_read);
        return Hidden(element, snapshot);
    }

    private bool Hidden(MutableNode n, WorkingSnapshot snapshot)
    {
        var unknown = new Stack<ulong>();
        bool hidden = false;
        for (n = ElementAt(n); !n.IsNull && !hidden; n = ElementAt(n.Parent))
        {
            if (_hidden.TryGetValue(n.Key, out bool known))
            {
                hidden = known;
                break;
            }

            unknown.Push(n.Key);
            hidden = _known!.GetStyle(snapshot.ToNode(n)).GetComputedValue("display") == "none";
        }

        // What makes one hidden is at or above every element walked over.
        while (unknown.TryPop(out ulong key))
        {
            _hidden[key] = hidden;
        }

        return hidden;
    }

    // A list of times that are not all zero.
    private static bool HasTime(string times) => times.AsSpan().IndexOfAnyInRange('1', '9') >= 0;

    private static readonly System.Buffers.SearchValues<char> s_zeroTimes = System.Buffers.SearchValues.Create("0.ms, ");

    // Almost every element has the initial 0s, and asking for a time's computed value parses it: that is kept for values that are not
    // written as zeros.
    private static bool MayHaveTime(ComputedStyle style, string property) =>
        style.GetValue(property) is not { } value || (value.Text.AsSpan().IndexOfAnyExcept(s_zeroTimes) >= 0 && HasTime(style.GetComputedValue(property)));

    private DocumentStyles CurrentStyles(out WorkingSnapshot snapshot)
    {
        Sync();
        snapshot = _host.Snapshot();
        MediaFeatures media = Features;
        // Checkedness, values and the other state of form controls are not edits; the cascade reads them from the document's form state (HTML §4.10.5.4).
        FormStateOverrides form = _host.Document.GetFormStateOverrides(snapshot);
        if (_styles is not null && _snapshot is not null && _snapshot.Version == snapshot.Version && _stylesRegistrations == Registrations.Count)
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

        if (_styles is not null && _snapshot is not null && _stylesRegistrations == Registrations.Count && _stylesMedia.Equals(media))
        {
            try
            {
                DocumentChanges changes = _host.Document.ChangesSince(_snapshot);
                _styles = _styles.Restyle(changes, _snapshot, snapshot).Styles;
                OwnStylePasses++;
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
            BaseUrl = _host.DocumentUrl is { Scheme: "about" } ? _host.DocumentObject.BaseUrl : _host.DocumentUrl?.AbsoluteUri,
            Resolver = url => _linkText.TryGetValue(url, out string? t) ? new StylesheetResource(t) : null,
        });
        context = context.WithFormState(form);
        _stylesForm = form;
        _styles = DocumentStyles.Create(snapshot.Document, context, options);
        OwnStylePasses++;
        _snapshot = snapshot;
        _stylesRegistrations = Registrations.Count;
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
    /// <param name="element">The element.</param>
    /// <param name="pseudo">The pseudo-element, or null.</param>
    /// <param name="own">Read the cascade's own styles even where a layout keeps some: the renderer's drop values that are out of range until computed.</param>
    public ComputedStyle? GetComputedStyle(Element element, string? pseudo, bool own = false)
    {
        MutableNode m = element.MNode;
        if (m.IsStale || !m.IsConnected)
        {
            return null;
        }

        if (!TryCurrentStyles(m, own, out DocumentStyles? styles, out OneHtmlNode node))
        {
            return null;
        }

        _read = styles;
        if (string.IsNullOrEmpty(pseudo))
        {
            return styles.GetStyle(node);
        }

        return ParsePseudo(pseudo) is { } kind ? styles.GetPseudoStyle(node, kind) : null;
    }

    // ---- media queries ----

    private void OnMediaChanged()
    {
        // The next rendering update evaluates the lists; computed styles pick the new features up on their next read.
        _host.Loop?.NoteWork();
        // A sheet on its way for media that no longer match stops holding scripts back.
        QueueBlockingChanged();
    }

    private readonly HashSet<MediaQueryList> _listened = [];

    internal void Keep(MediaQueryList list) => _listened.Add(list);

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
