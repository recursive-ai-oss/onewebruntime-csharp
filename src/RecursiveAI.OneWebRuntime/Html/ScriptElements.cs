using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Dom;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The behaviour of <c>&lt;script&gt;</c> elements (HTML §4.12.1 "The script element"): "prepare the script element" when one becomes
/// connected, gets a <c>src</c> or gets text, the execution lists that order scripts (§4.12.1.1 steps 31–32), "execute the script
/// element", <c>document.currentScript</c>, and the <c>load</c> and <c>error</c> events.
/// </summary>
/// <remarks>
/// <para><b>Types.</b> A classic script, a module script (<c>type="module"</c>) and an import map (<c>type="importmap"</c>, inline only) are
/// recognised; any other <c>type</c> is a data block and does nothing. <c>nomodule</c> skips classic scripts. <c>integrity</c> is checked
/// against the fetched bytes; <c>crossorigin</c> reaches the resolver as the request mode and credentials (CORS enforcement belongs to
/// the origin model).</para>
/// <para><b>Order.</b> A script created by the DOM is "force async" until its <c>async</c> attribute is touched or
/// <see cref="SetForceAsync"/> clears it, and runs as soon as it is fetched. Without async it joins the in-order list and runs in
/// insertion order. A parser-inserted script (<see cref="MarkParserInserted"/>) is prepared by the parser at its end tag: classic with
/// <c>src</c> blocks the parser until ready (<see cref="ParsingBlockingScriptReady"/>), with <c>defer</c> or as a module waits for
/// <see cref="DocumentFinishedParsing"/>. Inline classic scripts run at once. A module graph is fetched by the engine, which links and
/// evaluates a graph when it has all of it; to keep list order, the next module in a list is started when the previous one has
/// finished evaluating, or has finished fetching and is waiting on top-level <c>await</c>. A long script that is still being parsed off the
/// loop's thread (<see cref="PreparedScriptCache"/>) is not ready yet: what waits for it waits as for its fetch, and other tasks run.</para>
/// <para><b>Errors.</b> A failed fetch (including a module graph that failed to fetch) fires <c>error</c> at the element; a script that
/// throws is reported (HTML "report an exception") and fires nothing; a script with <c>src</c> that ran fires <c>load</c>.</para>
/// <para>Event-loop thread only.</para>
/// </remarks>
public sealed class ScriptElements : MutationHooks
{
    internal enum ScriptKind
    {
        None,
        Classic,
        Module,
        ImportMap,
    }

    private enum ListKind
    {
        None,
        ParsingBlocking,
        Deferred,
        InOrder,
        Asap,
    }

    private sealed class Entry(MutableNode node)
    {
        public MutableNode Node { get; } = node;

        public bool ParserInserted { get; set; }

        public bool ForceAsync { get; set; } = true;

        public ScriptKind Kind { get; set; }

        public ListKind List { get; set; }

        /// <summary>The name an inline script that had to wait runs under.</summary>
        public string? InlineName { get; set; }

        public bool HasSrc { get; set; }

        public bool HasAsync { get; set; }

        public bool HasDefer { get; set; }

        public Uri? Url { get; set; }

        public string Integrity { get; set; } = "";

        public string CrossOrigin { get; set; } = "";
        public string? ReferrerPolicy { get; set; }
        public string? Nonce { get; set; }
        public bool InsertedByParser { get; set; }

        /// <summary>The <c>charset</c> attribute, when it names an encoding.</summary>
        public string? Charset { get; set; }

        public string? Text { get; set; }

        /// <summary>The fetched script's parse, under way or done.</summary>
        public PreparedScriptCache.Parsing? Parse { get; set; }

        /// <summary>Fetched, and not ready only because its parse is still under way.</summary>
        public bool AwaitsParse { get; set; }

        public bool Ready { get; set; }

        public bool Failed { get; set; }

        public string? ModuleId { get; set; }

        public bool ModuleStarted { get; set; }

        public bool ModuleSettled { get; set; }

        /// <summary>The element's object, while the script has still to run or to fire its event.</summary>
        public Dom.Node? Held { get; set; }
    }

    private readonly ScriptingContext _context;
    private readonly HtmlEventLoop _loop;
    private readonly Dictionary<ulong, Entry> _entries = [];
    private readonly List<Entry> _deferred = [];
    private readonly List<Entry> _inOrder = [];
    private readonly List<(Entry Script, Task<FetchedText> Fetch)> _behindStyleSheets = [];
    private Entry? _parsingBlocking;
    private bool _parsingFinished;
    private Action? _afterDeferred;
    private int _asap;
    private readonly List<Entry> _asyncModules = [];
    private Action? _noAsap;
    // Scripts whose turn to run as soon as possible came while the parser or the deferred list stood for a parse.
    private readonly List<Entry> _heldAsap = [];
    private int _inlineCount;
    private readonly Dictionary<string, int> _inlineTexts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Text, int Earlier)> _inlineSources = new(StringComparer.Ordinal);

    internal ScriptElements(ScriptingContext context, MutableDocument document)
    {
        _context = context;
        _loop = context.Loop;
        context.Loop.Locate = LocateInline;
        document.AddMutationHooks(this, "script");
        context.Modules.Quiesced += AdvanceAll;
    }

    /// <summary>The script element whose classic script is running (<c>document.currentScript</c>), or a null node.</summary>
    public MutableNode CurrentScript { get; private set; }

    /// <summary>
    /// The depth of "execute the script element" calls on the stack (HTML "script nesting level"). The parser performs a microtask
    /// checkpoint when it returns to zero, in the one place HTML §13.2.6.4 asks for it.
    /// </summary>
    public int ScriptNestingLevel { get; private set; }

    /// <summary>Raised when the parser-blocking script has been fetched and may run; the parser then calls <see cref="ExecutePendingParsingBlockingScript"/>.</summary>
    public event Action<MutableNode>? ParsingBlockingScriptReady;

    /// <summary>Raised on the loop after a classic script element's script has run, before its <c>load</c> event is queued and before the parser goes on. Hosts use it to learn that a script such as a test harness has defined its API.</summary>
    public event Action<MutableNode>? ClassicScriptRan;

    /// <summary>The parser-blocking script that is waiting (HTML "pending parsing-blocking script"), or a null node.</summary>
    public MutableNode PendingParsingBlockingScript => _parsingBlocking?.Node ?? default;

    /// <summary>Marks a script element the parser created, before it is inserted (HTML "parser document" is set). The parser prepares it with <see cref="Prepare"/>.</summary>
    /// <param name="script">The element.</param>
    public void MarkParserInserted(MutableNode script)
    {
        Entry e = GetEntry(script);
        e.ParserInserted = true;
        e.ForceAsync = false;
    }

    /// <summary>Sets "force async" (the IDL <c>async</c> setter sets it false). A DOM-created script starts true.</summary>
    /// <param name="script">The element.</param>
    /// <param name="value">The new value.</param>
    public void SetForceAsync(MutableNode script, bool value) => GetEntry(script).ForceAsync = value;

    /// <summary>The element's "force async", or null when the loader has not seen it: it is then as the DOM made it.</summary>
    internal bool? ForceAsyncOf(MutableNode script) => _entries.TryGetValue(script.Key, out Entry? e) ? e.ForceAsync : null;

    // The element is about to be released.
    internal void Forget(ulong key) => _entries.Remove(key);

    private Entry GetEntry(MutableNode node)
    {
        if (!_entries.TryGetValue(node.Key, out Entry? e))
        {
            e = new Entry(node);
            _entries[node.Key] = e;
        }
        return e;
    }

    private static bool IsScript(MutableNode n) => !n.IsNull && n.Kind == NodeKind.Element && n.LocalName == "script" && n.Namespace == ElementNamespace.Html;

    // ---- hooks ----

    /// <summary>The number of parser calls on the stack: nodes the parser inserts while it is above zero are parser-inserted (HTML §4.12.1 "parser document").</summary>
    internal int ParserDepth { get; set; }

    /// <summary>True when the pending parsing-blocking script has been fetched (or failed) and may be executed.</summary>
    internal bool IsPendingParsingBlockingScriptReady => _parsingBlocking is { Ready: true } && !HasBlockingStyleSheet();

    /// <summary>HTML §4.2.4: whether a style sheet blocks scripts; a parser-inserted script waits for it. Set by the document's parser driver.</summary>
    internal Func<bool> HasBlockingStyleSheet { get; set; } = static () => false;

    /// <inheritdoc />
    public override void InsertionSteps(MutableNode inserted)
    {
        if (IsScript(inserted) && Dom.MarkupFragments.InsertingParsedFragment)
        {
            // HTML §13.4: the fragment parser marks the script elements it makes as "already started", so they never run.
            // The fragment parser is an HTML parser too, so "force async" is off (HTML §4.12.1).
            Entry parsed = GetEntry(inserted);
            _context.Dom!.SetScriptStarted(inserted);
            parsed.ForceAsync = false;
        }
        else if (ParserDepth > 0 && IsScript(inserted))
        {
            MarkParserInserted(inserted);
        }
    }

    /// <inheritdoc />
    public override void PostConnectionSteps(MutableNode connected)
    {
        if (IsScript(connected) && !ParserPending(connected))
        {
            Prepare(connected);
        }
    }

    /// <inheritdoc />
    public override void ChildrenChangedSteps(MutableNode parent)
    {
        if (IsScript(parent) && parent.IsConnected && !ParserPending(parent))
        {
            Prepare(parent);
        }
    }

    /// <inheritdoc />
    public override void AttributeChangeSteps(MutableNode element, string localName, AttributeNamespace ns, string? oldValue, string? value)
    {
        if (!IsScript(element))
        {
            return;
        }
        if (localName == "async" && value is not null)
        {
            GetEntry(element).ForceAsync = false;
        }
        else if (localName == "src" && value is not null && element.IsConnected && !ParserPending(element))
        {
            Prepare(element);
        }
    }

    private bool ParserPending(MutableNode n) => _entries.TryGetValue(n.Key, out Entry? e) && e.ParserInserted && !_context.Dom!.ScriptStarted(n);

    // ---- prepare the script element (HTML §4.12.1.1) ----

    /// <summary>
    /// HTML "prepare the script element". Called by the hooks for DOM changes and by the parser for parser-inserted scripts; does nothing
    /// for a script that already started, has nothing to run, is not connected, or is a data block.
    /// </summary>
    /// <param name="el">The script element.</param>
    public void Prepare(MutableNode el)
    {
        Entry st = GetEntry(el);
        if (_context.Dom!.ScriptStarted(el))
        {
            return;
        }
        bool parserInserted = st.ParserInserted;
        // HTML prepare the script element: the parser document is cleared here and set back once the script is known to run, so an
        // empty or data block script the parser made runs later, when script gives it text or a source.
        st.ParserInserted = false;
        st.HasAsync = el.HasAttribute("async");
        st.HasDefer = el.HasAttribute("defer");
        if (parserInserted && !st.HasAsync)
        {
            st.ForceAsync = true;
        }
        string source = el.TextContent;
        st.HasSrc = el.HasAttribute("src");
        if (!st.HasSrc && source.Length == 0)
        {
            return;
        }
        if (!el.IsConnected)
        {
            return;
        }
        ScriptKind kind = DetermineKind(el);
        if (kind == ScriptKind.None)
        {
            return;
        }
        if (parserInserted)
        {
            st.ParserInserted = true;
            st.ForceAsync = false;
        }
        _context.Dom!.SetScriptStarted(el);
        // Scripting is disabled here, or the document is unloaded or its frame gone: the element has started all the same, and runs nowhere later.
        if (_context.ScriptingDisabled || _context.IsDiscarded || _context.Navigable is { IsDetached: true })
        {
            return;
        }

        st.Kind = kind;
        if (kind == ScriptKind.Classic && el.HasAttribute("nomodule"))
        {
            return;
        }
        // HTML prepare the script element: a classic script with both "event" and "for" runs only when they say the window's load.
        if (kind == ScriptKind.Classic && el.GetAttribute("for") is { } target && el.GetAttribute("event") is { } handled
            && (!target.Trim(' ', '\t', '\n', '\f', '\r').Equals("window", StringComparison.OrdinalIgnoreCase)
                || handled.Trim(' ', '\t', '\n', '\f', '\r') is var name && !name.Equals("onload", StringComparison.OrdinalIgnoreCase) && !name.Equals("onload()", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        st.Integrity = (el.GetAttribute("integrity") ?? "").Trim();
        st.Nonce = CspNonce.Of(_context.Dom!, el);
        st.InsertedByParser = parserInserted;
        st.CrossOrigin = NormalizeCrossOrigin(el.GetAttribute("crossorigin"));
        st.ReferrerPolicy = Fetch.Referrers.Token(el.GetAttribute("referrerpolicy"));
        st.Charset = el.GetAttribute("charset") is { } label && RecursiveAI.OneHtml.Encodings.WhatwgEncoding.ForLabel(label) is not null ? label : null;
        // HTML "prepare the script element": addresses resolve against the document base URL.
        Uri baseUrl = Uri.TryCreate(_context.DocumentObject?.BaseUrl, UriKind.Absolute, out Uri? documentBase) ? documentBase : _context.Modules.DocumentUrl;
        if (st.HasSrc)
        {
            string src = el.GetAttribute("src") ?? "";
            if (src.Length == 0 || kind == ScriptKind.ImportMap || !UrlResolution.TryResolve(baseUrl, src, _context.DocumentObject?.UrlEncoding, out Uri? url))
            {
                QueueEvent(st, "error");
                return;
            }
            st.Url = url;
        }

        // A script that runs later, and tells the element how it went, needs the element until then, in a tree or not.
        if (st.HasSrc || kind == ScriptKind.Module)
        {
            st.Held = _context.Dom?.Wrap(el);
        }

        // CSP: an inline script needs the policy's leave before anything is made of it.
        if (!st.HasSrc && !_context.Csp.AllowsInline(Csp.InlineKind.Script, source, st.Nonce, el, st.InsertedByParser))
        {
            return;
        }

        if (kind != ScriptKind.ImportMap)
        {
            _context.Modules.SetNonce((st.Url ?? baseUrl).AbsoluteUri, st.Nonce);
        }

        switch (kind)
        {
            case ScriptKind.ImportMap:
                RegisterImportMap(source, baseUrl);
                return;
            case ScriptKind.Classic when st.HasSrc:
                PrepareFetchedClassic(st);
                return;
            // A script written by a running script (a script nesting level above one) runs at once.
            case ScriptKind.Classic when parserInserted && ScriptNestingLevel == 0 && HasBlockingStyleSheet():
                // HTML prepare the script element: a parser-inserted inline classic script waits while a style sheet blocks scripts.
                st.List = ListKind.ParsingBlocking;
                st.Text = source;
                st.InlineName = InlineScriptName(baseUrl, source, parserInserted);
                st.Ready = true;
                _parsingBlocking = st;
                return;
            case ScriptKind.Classic:
                ExecuteClassic(st, source, InlineScriptName(baseUrl, source, parserInserted));
                return;
            default:
                PrepareModule(st, source, baseUrl);
                return;
        }
    }

    private string InlineScriptName(Uri baseUrl, string source, bool parserInserted)
    {
        _inlineCount++;
        string name = SourceUrl(source) ?? baseUrl.AbsoluteUri.Split('#')[0] + "#inline-script-" + _inlineCount;
        RememberInline(name, source, parserInserted);
        return name;
    }

    private void RememberInline(string name, string source, bool parserInserted)
    {
        if (parserInserted && source.Length > 0)
        {
            // Scripts with the same text are told apart by their order in the document.
            int earlier = _inlineTexts.GetValueOrDefault(source);
            _inlineTexts[source] = earlier + 1;
            _inlineSources[name] = (source, earlier);
        }
    }

    // Browsers name a script by its last "//# sourceURL=" comment, in stacks and in the errors they report (ECMA-426 describes such
    // magic comments for source maps). Only a comment alone on its line is read, which keeps the name out of strings; scripts fetched by
    // URL keep their address, which dynamic import() resolves against.
    private static string? SourceUrl(string source)
    {
        for (int at = source.LastIndexOf("sourceURL=", StringComparison.Ordinal); at >= 4; at = source.LastIndexOf("sourceURL=", at - 1, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> before = source.AsSpan(0, at);
            if (!before.EndsWith("//# ", StringComparison.Ordinal) && !before.EndsWith("//@ ", StringComparison.Ordinal)
                || !before[(before.LastIndexOf('\n') + 1)..^4].IsWhiteSpace())
            {
                continue;
            }

            ReadOnlySpan<char> value = source.AsSpan(at + "sourceURL=".Length);
            int end = value.IndexOf('\n');
            value = (end < 0 ? value : value[..end]).Trim();
            if (!value.IsEmpty && value.IndexOfAny(" \t\"'") < 0)
            {
                return value.ToString();
            }
        }

        return null;
    }

    // HTML "report an exception": the filename and line of an error in an inline script are the document's address and the line in the
    // document, not a line counted from the start of the script. Worked out only when an error is reported.
    private ErrorReport LocateInline(ErrorReport report)
    {
        if (!_inlineSources.TryGetValue(report.Source, out (string Text, int Earlier) script) || _context.Parser is not { } parser)
        {
            return report;
        }
        string document = parser.SourceText();
        int at = -1;
        for (int found = 0; found <= script.Earlier;)
        {
            at = document.IndexOf(script.Text, at + 1, StringComparison.Ordinal);
            if (at < 0)
            {
                return report; // written by document.write, or the input was not read as the parser read it
            }
            if (at > 0 && document[at - 1] == '>' && document.AsSpan(at + script.Text.Length).StartsWith("</script", StringComparison.OrdinalIgnoreCase))
            {
                found++;
            }
        }
        ReadOnlySpan<char> before = document.AsSpan(0, at);
        int line = before.Count('\n') + 1;
        int column = at - before.LastIndexOf('\n');
        return new ErrorReport(report.Message)
        {
            // A script named by a sourceURL comment is reported under that name, at its place in the document.
            Source = report.Source.Contains("#inline-script-", StringComparison.Ordinal) || report.Source.Contains("#inline-module-", StringComparison.Ordinal)
                ? _context.Modules.DocumentUrl.AbsoluteUri.Split('#')[0] : report.Source,
            Line = line + report.Line - 1,
            Column = report.Line == 1 ? column + report.Column - 1 : report.Column,
            Value = report.Value,
            Exception = report.Exception,
            Stack = report.Stack,
        };
    }

    private static string NormalizeCrossOrigin(string? value) =>
        value is null ? "" : value.Equals("use-credentials", StringComparison.OrdinalIgnoreCase) ? "use-credentials" : "anonymous";

    // HTML §4.12.1.1 step "determine the script's type".
    internal static ScriptKind DetermineKind(MutableNode el)
    {
        string? type = el.GetAttribute("type");
        string? language = el.GetAttribute("language");
        string t;
        if (type is null)
        {
            t = string.IsNullOrEmpty(language) ? "text/javascript" : "text/" + language;
        }
        else
        {
            t = type.Trim(' ', '\t', '\n', '\f', '\r');
            if (t.Length == 0)
            {
                t = "text/javascript";
            }
        }
        // A JavaScript MIME type essence match compares the whole value, so a type with parameters is a data block.
        string essence = t.ToLowerInvariant();
        if (ScriptFetcher.IsJavaScriptMimeType(essence))
        {
            return ScriptKind.Classic;
        }
        return essence switch
        {
            "module" => ScriptKind.Module,
            "importmap" => ScriptKind.ImportMap,
            _ => ScriptKind.None,
        };
    }

    private void RegisterImportMap(string json, Uri baseUrl)
    {
        foreach (string warning in _context.Modules.RegisterImportMap(json, baseUrl))
        {
            _context.Console.Warn(warning);
        }
    }

    // ---- classic scripts ----

    private void PrepareFetchedClassic(Entry st)
    {
        if (st.ParserInserted && st.HasDefer && !st.HasAsync)
        {
            st.List = ListKind.Deferred;
            _deferred.Add(st);
        }
        else if (st.ParserInserted && !st.HasAsync)
        {
            st.List = ListKind.ParsingBlocking;
            _parsingBlocking = st;
        }
        else if (!st.HasAsync && !st.ForceAsync)
        {
            st.List = ListKind.InOrder;
            _inOrder.Add(st);
        }
        else
        {
            st.List = ListKind.Asap;
            _asap++;
        }
        var request = new ResourceRequest(st.Url!, ResourceKind.Script)
        {
            Referrer = _context.Modules.DocumentUrl,
            InitiatorOrigin = _context.Environment.InitiatorOrigin,
            Integrity = st.Integrity,
            ReferrerPolicy = st.ReferrerPolicy,
            Nonce = st.Nonce,
            ParserInserted = st.InsertedByParser,
            Mode = st.CrossOrigin.Length == 0 ? "no-cors" : "cors",
            // HTML "create a potential-CORS request": without crossorigin the request is no-cors and takes credentials.
            Credentials = st.CrossOrigin is "" or "use-credentials" ? "include" : "same-origin",
        };
        // The fetch counts as an external operation until its result task is queued, so a host that decides the page is idle waits for it.
        _loop.BeginExternal();
        Task<FetchedText> fetch = _context.PolicyRefuses(request)
            ? Task.FromException<FetchedText>(new ResourceResolverException("Content Security Policy does not allow the script."))
            : ScriptFetcher.FetchTextAsync(new Files.BlobUrlResolver(_context.Environment.BlobUrls, _context.Realm.Host.Resolver), request, st.Charset ?? _context.DocumentObject?.CharacterSet ?? "UTF-8", CancellationToken.None).AsTask();
        PreparedScriptCache? cache = _context.PreparedScripts;
        string name = st.Url!.AbsoluteUri;
        // A script that blocks the parser, or is deferred, and that the host answered at once is ready now, as one a browser requested
        // ahead of the parser is (HTML, speculative HTML parsing). Waiting a turn for it would run scripts that do not block the
        // parser first, which a browser's higher priority for these avoids. The order of network tasks is the user agent's to choose.
        // One that a script wrote still waits for that script to end (document.write returns before it runs).
        // A long script that is still being parsed is not ready: the parser and the lists wait for it as for its fetch, and the loop goes on.
        PreparedScriptCache.Parsing? parse = null;
        if (st.List is ListKind.ParsingBlocking or ListKind.Deferred && fetch.IsCompleted && !(_loop.Microtasks is Hosting.MicrotaskQueue queue && queue.IsScriptRunning()))
        {
            parse = fetch.IsCompletedSuccessfully ? cache?.Load(name, fetch.Result.Text, isModule: false) : null;
            if (parse?.Pending is null)
            {
                st.Parse = parse;
                OnClassicFetched(st, fetch);
            }
            else
            {
                GoOnAfterParse(st, fetch, parse);
            }
            _loop.EndExternal();
            return;
        }
        _ = fetch.ContinueWith(
            (task, _) =>
            {
                try
                {
                    // Every check of the load is part of the fetch: only a script that passed them is looked up.
                    PreparedScriptCache.Parsing? parsing = task.IsCompletedSuccessfully ? cache?.Load(name, task.Result.Text, isModule: false) : null;
                    // The fetch's own task comes first: what waits for the parse is known from then on, in the order the fetches ended.
                    _loop.QueueTask(TaskSource.Networking, () => GoOnAfterParse(st, task, parsing));
                }
                finally
                {
                    _loop.EndExternal();
                }
            },
            null,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // On the loop's thread: goes on with a fetched script now, or once its parse is done.
    private void GoOnAfterParse(Entry st, Task<FetchedText> task, PreparedScriptCache.Parsing? parse)
    {
        st.Parse = parse;
        if (parse?.Pending is null)
        {
            OnClassicFetched(st, task);
            return;
        }
        st.AwaitsParse = true;
        if (st.List == ListKind.ParsingBlocking)
        {
            parse.Hurry();
        }
        _loop.QueueTaskAfterParse(parse, TaskSource.Networking, () =>
        {
            st.AwaitsParse = false;
            OnClassicFetched(st, task);
            ReleaseHeldAsap();
        });
    }

    // A script that blocks the parser, or is next of the deferred ones once parsing has ended, runs before the async scripts that arrive
    // after it, as when it needs no time to be parsed: browsers fetch these at a lower priority, and the order of network tasks is the user
    // agent's to choose. Everything else goes on meanwhile.
    private bool ScriptsWaitForParse => _parsingBlocking is { AwaitsParse: true } || (_parsingFinished && _deferred is [{ AwaitsParse: true }, ..]);

    private void ReleaseHeldAsap()
    {
        if (_heldAsap.Count == 0 || ScriptsWaitForParse)
        {
            return;
        }
        foreach (Entry held in _heldAsap)
        {
            _loop.QueueLowPriorityTask(() => ExecuteAsap(held));
        }
        _heldAsap.Clear();
    }

    /// <summary>Set by the parser: true while it waits and a style sheet is blocking scripts.</summary>
    internal Func<bool> ParserWaitsForStyleSheets { get; set; } = static () => false;

    // Called after the parser has had its turn at a change in the blocking style sheets.
    internal void StyleSheetsChanged()
    {
        // HTML "the end": the scripts that wait for the end of parsing also wait for the sheets that block scripts.
        if (_parsingFinished && _deferred.Count > 0 && !HasBlockingStyleSheet())
        {
            _loop.QueueTask(TaskSource.Networking, () => Advance(_deferred, gate: true));
        }

        if (_behindStyleSheets.Count == 0 || ParserWaitsForStyleSheets())
        {
            return;
        }
        foreach ((Entry st, Task<FetchedText> task) in _behindStyleSheets)
        {
            _loop.QueueTask(TaskSource.Networking, () => OnClassicFetched(st, task));
        }
        _behindStyleSheets.Clear();
    }

    private void OnClassicFetched(Entry st, Task<FetchedText> task)
    {
        // Browsers request the style sheets further down the document ahead of the parser (HTML, speculative HTML parsing)
        // and before the low-priority requests scripts make, so those sheets arrive first and the parser moves on before such a
        // script runs. Here a sheet is requested when its element is reached, so a script that does not block the parser counts
        // as arriving after the sheets the parser is waiting for. The order of network tasks is the user agent's to choose.
        if (st.List is ListKind.Asap or ListKind.InOrder && ParserWaitsForStyleSheets())
        {
            _behindStyleSheets.Add((st, task));
            return;
        }
        st.Ready = true;
        if (task.IsCompletedSuccessfully)
        {
            st.Text = task.Result.Text;
            if (task.Result.Opaque)
            {
                // HTML "muted errors": what goes wrong in a cross-origin script is not described to the page.
                _loop.MutedSources.Add(st.Url!.AbsoluteUri);
                _loop.MutedSources.Add(task.Result.Url.AbsoluteUri);
            }
        }
        else
        {
            st.Failed = true;
        }
        switch (st.List)
        {
            case ListKind.Asap:
                _loop.QueueLowPriorityTask(() => ExecuteAsap(st));
                break;
            case ListKind.InOrder:
                Advance(_inOrder, gate: true);
                break;
            case ListKind.Deferred:
                Advance(_deferred, _parsingFinished);
                break;
            case ListKind.ParsingBlocking:
                ParsingBlockingScriptReady?.Invoke(st.Node);
                break;
            default:
                break;
        }
    }

    private void ExecuteAsap(Entry st)
    {
        if (ScriptsWaitForParse)
        {
            _heldAsap.Add(st);
            return;
        }
        try
        {
            ExecuteFetchedClassic(st);
        }
        finally
        {
            _asap--;
            NotifyNoAsapScripts();
        }
    }

    // HTML "the end": the load event waits for the scripts that run as soon as possible and those that run in order as soon as possible.
    // A module is one until its graph has arrived and it has started; top-level await holds nothing back.
    internal bool HasAsapScripts
    {
        get
        {
            PruneAsyncModules();
            return _asap > 0 || _inOrder.Count > 0 || _asyncModules.Count > 0;
        }
    }

    private void PruneAsyncModules() => _asyncModules.RemoveAll(e => e.ModuleSettled || _context.Modules.IsQuiescent);

    private void NotifyNoAsapScripts()
    {
        PruneAsyncModules();
        if (_noAsap is { } waiting && !HasAsapScripts)
        {
            _noAsap = null;
            waiting();
        }
    }

    internal void WhenNoAsapScripts(Action callback) => _noAsap += callback;

    /// <summary>Runs the parser-blocking script once it is ready (HTML "execute the pending parsing-blocking script"). Does nothing when none is ready.</summary>
    public void ExecutePendingParsingBlockingScript()
    {
        Entry? st = _parsingBlocking;
        if (st is null || !st.Ready || HasBlockingStyleSheet())
        {
            return;
        }
        _parsingBlocking = null;
        ExecuteFetchedClassic(st);
    }

    /// <summary>Forgets the script a parser was waiting for: its document was opened again.</summary>
    internal void DropPendingParsingBlockingScript()
    {
        _parsingBlocking = null;
        ReleaseHeldAsap();
    }

    private void ExecuteFetchedClassic(Entry st)
    {
        if (st.Failed || st.Text is null)
        {
            FireEvent(st, "error");
            return;
        }
        ExecuteClassic(st, st.Text, st.Url?.AbsoluteUri ?? st.InlineName!, st.Parse);
        // HTML "execute the script element": load fires now, before the next script of a list can run.
        if (st.HasSrc)
        {
            FireEvent(st, "load");
        }
    }

    // HTML "execute the script element" for a classic script: currentScript, the nesting level, "run a classic script".
    private void ExecuteClassic(Entry st, string text, string name, Lazy<PreparedSource?>? parse = null)
    {
        MutableNode previous = CurrentScript;
        CurrentScript = st.Node.GetRootNode().IsShadowRoot ? default : st.Node;
        ScriptNestingLevel++;
        // HTML §4.12.1.1: a script element is parser-inserted only when the parser itself inserts it; one that a running script creates and
        // inserts, even while the parser waits for that script, is not.
        int depth = ParserDepth;
        ParserDepth = 0;
        var input = st.HasSrc ? KeepDocument() : null;
        try
        {
            _context.RunClassicScript(text, name, parse?.Value);
        }
        finally
        {
            if (input is not null)
            {
                input.IgnoreDestructiveWritesCounter--;
            }
            ParserDepth = depth;
            ScriptNestingLevel--;
            CurrentScript = previous;
        }
        ClassicScriptRan?.Invoke(st.Node);
    }

    // ---- module scripts ----

    private void PrepareModule(Entry st, string source, Uri baseUrl)
    {
        if (st.HasSrc)
        {
            st.ModuleId = st.Url!.AbsoluteUri;
            // Its own nonce, or an empty one for none: the fallback to the referrer's is for what a script imports, not for elements.
            _context.Modules.SetEntryOptions(st.Url, new ModuleFetchOptions { Integrity = st.Integrity, CrossOrigin = st.CrossOrigin, ReferrerPolicy = st.ReferrerPolicy, Nonce = st.Nonce ?? string.Empty, ParserInserted = st.InsertedByParser });
            // HTML "prepare the script element": the fetch begins here, not when the script's turn to run comes.
            _context.Modules.StartEntryFetch(st.Url);
        }
        else
        {
            st.ModuleId = _context.Modules.RegisterInlineModule(source, baseUrl);
            RememberInline(st.ModuleId, source, st.ParserInserted);
        }
        if (st.ParserInserted && !st.HasAsync)
        {
            st.List = ListKind.Deferred;
            _deferred.Add(st);
            Advance(_deferred, _parsingFinished);
        }
        else if (!st.HasAsync && !st.ForceAsync)
        {
            st.List = ListKind.InOrder;
            _inOrder.Add(st);
            Advance(_inOrder, gate: true);
        }
        else
        {
            st.List = ListKind.Asap;
            _asyncModules.Add(st);
            StartModule(st);
            NotifyNoAsapScripts();
        }
    }

    private void StartModule(Entry st)
    {
        st.ModuleStarted = true;
        MutableNode previous = CurrentScript;
        CurrentScript = default;
        ScriptNestingLevel++;
        var input = KeepDocument();
        try
        {
            JsValue promise = _context.StartModule(st.ModuleId!);
            JsPromise? tracked = _context.Realm.Js.AsPromise(promise);
            tracked?.OnSettled((state, value) =>
            {
                st.ModuleSettled = true;
                if (state == JsPromiseState.Rejected)
                {
                    // A graph that failed to fetch is an error event; a module that threw is a reported exception (HTML "run a module script").
                    if (WebModuleLoader.IsFetchFailure(_context.Realm.Js, value))
                    {
                        FireEvent(st, "error");
                    }
                    else
                    {
                        _loop.ReportException(ErrorReport.FromRejection(value, tracked));
                    }
                }
                else if (st.HasSrc)
                {
                    FireEvent(st, "load");
                }
                else
                {
                    st.Held = null;
                }
                AdvanceAll();
            });
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            st.ModuleSettled = true;
            _loop.ReportException(ErrorReport.FromException(e));
        }
        finally
        {
            if (input is not null)
            {
                input.IgnoreDestructiveWritesCounter--;
            }
            ScriptNestingLevel--;
            CurrentScript = previous;
        }
    }

    // HTML "execute the script element": while a script from a file or a module runs, a write with no insertion point does nothing, so one
    // that arrives late (an async script's document.write) does not open the document again and erase the page.
    private OneHtml.Parsing.DocumentInput? KeepDocument()
    {
        var input = _context.Parser?.Input;
        if (input is not null)
        {
            input.IgnoreDestructiveWritesCounter++;
        }
        return input;
    }

    // ---- ordering ----

    private void AdvanceAll()
    {
        Advance(_inOrder, gate: true);
        Advance(_deferred, _parsingFinished);
        NotifyNoAsapScripts();
    }

    private bool _advancing;

    private void Advance(List<Entry> list, bool gate)
    {
        if (!gate || _advancing)
        {
            return;
        }
        _advancing = true;
        try
        {
            while (list.Count > 0)
            {
                if (ReferenceEquals(list, _deferred) && HasBlockingStyleSheet())
                {
                    return;
                }

                Entry e = list[0];
                if (e.Kind == ScriptKind.Classic)
                {
                    if (!e.Ready)
                    {
                        return;
                    }
                    list.RemoveAt(0);
                    ExecuteFetchedClassic(e);
                    continue;
                }
                if (!e.ModuleStarted)
                {
                    StartModule(e);
                }
                if (!e.ModuleSettled && !_context.Modules.IsQuiescent)
                {
                    return;
                }
                list.RemoveAt(0);
            }
        }
        finally
        {
            _advancing = false;
        }

        NotifyDeferredRan();
        NotifyNoAsapScripts();
    }

    /// <summary>
    /// The parser has finished (HTML "the end", step "execute the list of scripts that will execute when the document has finished
    /// parsing"): deferred scripts and module scripts run now, in order.
    /// </summary>
    public void DocumentFinishedParsing()
    {
        _parsingFinished = true;
        Advance(_deferred, gate: true);
    }

    // True while a deferred or module script is still to run before DOMContentLoaded.
    internal bool HasDeferredScripts => _deferred.Count > 0;

    // HTML "the end": DOMContentLoaded comes after the last of those scripts, which may still be on its way. Runs the continuation now when
    // none is left.
    internal void WhenDeferredScriptsRan(Action continuation)
    {
        _afterDeferred = continuation;
        NotifyDeferredRan();
    }

    private void NotifyDeferredRan()
    {
        if (_deferred.Count == 0 && _afterDeferred is { } continuation)
        {
            _afterDeferred = null;
            continuation();
        }
    }

    // HTML "queue an element task on the networking task source to fire an event".
    private void QueueEvent(Entry st, string type) => _loop.QueueTask(TaskSource.Networking, () => FireEvent(st, type));

    // Non-bubbling, not cancelable.
    private void FireEvent(Entry st, string type)
    {
        if (!st.Node.IsStale)
        {
            EventDispatcher.Dispatch(new EventTargetRef(st.Node), new DomEvent(type) { IsTrusted = true }, _context.Document?.EventHooks);
        }

        st.Held = null;
    }
}
