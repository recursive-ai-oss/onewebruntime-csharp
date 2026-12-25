using System;
using System.Threading;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The HTML parser of a document on the event loop (HTML §13.2 with scripting, §8.4 dynamic markup insertion). It feeds input to
/// OneHtml's incremental parser one task at a time and, at each script end tag, runs the steps the standard puts there: the microtask
/// checkpoint, "prepare the script element", and waiting for a parsing-blocking script before the parser goes on. It also takes
/// <c>document.open</c>, <c>write</c> and <c>close</c>.
/// </summary>
/// <remarks>
/// <para><b>Tasks.</b> <see cref="Feed(ReadOnlyMemory{byte})"/> and <see cref="End"/> queue one networking task each, as arriving chunks of the
/// document do (HTML §13.2.? "the networking task source"); a parser-blocking script that is still being fetched makes the parser wait without
/// holding the loop, and it resumes in the task that delivers the script.</para>
/// <para><b>Pauses.</b> A parser that has worked for a tenth of a second on the page's clock stops after the next script it runs and goes on in a
/// later task, as if the rest of the document had not arrived yet: input, timers and the host's drawing take their turn in between, so a long page
/// shows its beginning while it loads. It never stops while a script is on the stack, while a style sheet blocks, inside <c>document.write</c> or
/// in a document that <c>document.open</c> reopened. A host on virtual time, whose clock stands still while scripts run, sees no pause.</para>
/// <para><b>Nesting.</b> A script that calls <c>document.write</c> may write another script. That script runs inside the write, as the
/// standard's insertion point rules say; a nested script that has to be fetched first leaves the parser paused, and the outermost
/// waiting step resumes every level in turn.</para>
/// <para><b>Style sheets.</b> A parser-inserted script waits while a linked style sheet that applies to all media is still being fetched
/// (HTML §4.2.4); the parser resumes in the task that delivers the sheet. Links with other media queries do not block.</para>
/// <para>Event-loop thread only.</para>
/// </remarks>
public sealed class DocumentParser : IDocumentInput
{
    private readonly ScriptingContext _context;
    private readonly ScriptElements _scripts;
    private readonly DocumentInput _input;
    private int _owed;
    private bool _waiting;
    // How long the parser works before it lets other tasks run.
    private const double PauseAfterMilliseconds = 100;
    // Between two tasks of the parser; input that arrives meanwhile is held, as while it waits for a script.
    private bool _paused;
    // document.open took the document over while input of the response was held back or still to come: the rest of it is dropped.
    private bool _cutOff;
    private double _runStarted;
    private int _running;

    internal DocumentParser(ScriptingContext context)
    {
        _context = context;
        _scripts = context.Scripts ?? throw new InvalidOperationException("The script environment has no document tree.");
        _input = new DocumentInput(context.Document!, host: new OpenHost(this));
        _scripts.ParsingBlockingScriptReady += _ => OnBlockingScriptReady();
        if (context.Dom is { } dom)
        {
            // HTML §4.2.4: scripts wait while a style sheet blocks them; the parser resumes when the sheet loads or fails.
            _scripts.HasBlockingStyleSheet = () => dom.Styles.HasScriptBlockingStyleSheet;
            dom.Styles.ScriptBlockingChanged += OnBlockingScriptReady;
            _scripts.ParserWaitsForStyleSheets = () => _waiting && dom.Styles.HasScriptBlockingStyleSheet;
            dom.Styles.ScriptBlockingChanged += _scripts.StyleSheetsChanged;
        }
    }

    /// <summary>Called when the parser reached the end of the document, in the task that read the last token; null runs the default "the end" steps.</summary>
    public Action? Finished { get; set; }

    /// <summary>The document-level state of HTML §8.4: the active parser, the counters and the host's open steps.</summary>
    internal DocumentInput Input => _input;

    /// <summary>Makes <paramref name="parser"/> the parser of the document's navigation (its document must be this one).</summary>
    /// <param name="parser">The parser, built into the document of the script environment.</param>
    public void Attach(IncrementalParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _input.Attach(parser);
        _cutOff = false;
        _context.DocumentObject!.BeginLoading();
    }

    /// <summary>
    /// Starts the navigation of a document that was parsed as a whole, as XML is (HTML §13.3 the XML parser does not wait for scripts here): in one
    /// task the scripts of the tree are prepared in tree order as the XML parser would have inserted them, each parsing-blocking script finishing
    /// before the next, and then the document ends as <see cref="Finished"/> or the default "the end" steps say.
    /// </summary>
    public void AttachParsed()
    {
        _context.DocumentObject!.BeginLoading();
        _runningParsed = true;
        _xmlScripts.Clear();
        MutableDocument doc = _context.Document!;
        for (MutableNode n = doc.Root; !n.IsNull; n = Dom.DomHost.NextInTree(n, doc.Root))
        {
            if (n.Kind == NodeKind.Element)
            {
                // The tree was built before the script environment, so no insertion steps have seen it.
                _context.Refresh?.InsertionSteps(n);
                _context.FrameElements?.InsertionSteps(n);
            }

            if (n.Kind == NodeKind.Element && n.LocalName == "script" && n.Namespace is ElementNamespace.Html or ElementNamespace.Svg)
            {
                _xmlScripts.Add(n);
            }
        }

        _xmlNext = 0;
        _context.Loop.QueueTask(TaskSource.Networking, StepXml);
    }

    private readonly System.Collections.Generic.List<MutableNode> _xmlScripts = [];
    private int _xmlNext;
    private bool _xmlWaiting;
    // The scripts of a document that was parsed before they could run are being run; the parser has no insertion point.
    private bool _runningParsed;

    private void StepXml()
    {
        _running++;
        _scripts.ParserDepth++;
        try
        {
            for (;;)
            {
                // A script fetched for an earlier element holds the parser until it has run (HTML "execute the pending parsing-blocking script").
                while (!_scripts.PendingParsingBlockingScript.IsNull)
                {
                    if (!_scripts.IsPendingParsingBlockingScriptReady)
                    {
                        _xmlWaiting = true;
                        return;
                    }

                    _scripts.ExecutePendingParsingBlockingScript();
                }

                if (_xmlNext >= _xmlScripts.Count)
                {
                    break;
                }

                MutableNode script = _xmlScripts[_xmlNext++];
                _context.PerformParserCheckpoint();
                _scripts.MarkParserInserted(script);
                _scripts.Prepare(script);
            }
        }
        finally
        {
            _scripts.ParserDepth--;
            _running--;
        }

        _runningParsed = false;
        Finish();
    }

    /// <summary>Queues a task that gives the parser a chunk of the document's bytes.</summary>
    /// <param name="bytes">The bytes; they are copied.</param>
    public void Feed(ReadOnlyMemory<byte> bytes)
    {
        byte[] copy = bytes.ToArray();
        _fed.Add(copy);
        _context.Loop.QueueTask(TaskSource.Networking, () => Step(p => p.Feed(copy)));
    }

    /// <summary>Queues a task that gives the parser a chunk of characters.</summary>
    /// <param name="text">The text.</param>
    public void Feed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _fed.Add(text);
        _context.Loop.QueueTask(TaskSource.Networking, () => Step(p => p.Feed(text)));
    }

    // What the parser was fed, kept so that an error in an inline script can be given its place in the document.
    private readonly System.Collections.Generic.List<object> _fed = [];
    private string? _sourceText;
    private int _sourceChunks;

    /// <summary>The fed input as text with newlines normalized (HTML §13.2.3.5); bytes are read as UTF-8, or Latin-1 for other encodings.</summary>
    internal string SourceText()
    {
        if (_sourceText is null || _sourceChunks != _fed.Count)
        {
            System.Text.Encoding encoding = _context.DocumentObject?.CharacterSet is null or "UTF-8" ? System.Text.Encoding.UTF8 : System.Text.Encoding.Latin1;
            var text = new System.Text.StringBuilder();
            foreach (object chunk in _fed)
            {
                text.Append(chunk as string ?? encoding.GetString((byte[])chunk));
            }
            _sourceChunks = _fed.Count;
            _sourceText = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }
        return _sourceText;
    }

    // Input the parser takes in the caller's turn: the tree an opened window has before any task runs.
    internal void FeedNow(string text) => Step(p => p.Feed(text));

    /// <summary>Queues a task that tells the parser the input has ended.</summary>
    public void End() => _context.Loop.QueueTask(TaskSource.Networking, () => Step(p => p.End()));

    private void Step(Func<IncrementalParser, ParserResult> call)
    {
        if (_input.ActiveParser is not { } parser || (_cutOff && parser.IsScriptCreated))
        {
            return;
        }
        if (_waiting || _paused)
        {
            // Input that arrives while the parser is stopped is read when it goes on.
            _held.Add(call);
            return;
        }
        Run(() => call(parser));
    }

    private readonly System.Collections.Generic.List<Func<IncrementalParser, ParserResult>> _held = [];

    // The parser driver (see the class remarks): handles each stop of the parser until it needs input or waits for a script.
    private void Run(Func<ParserResult> first)
    {
        _running++;
        _scripts.ParserDepth++;
        _runStarted = _context.Environment.Clock.MonotonicMilliseconds;
        try
        {
            ParserResult r;
            try
            {
                r = first();
            }
            catch (Exception e) when (IsParserFailure(e))
            {
                _context.Loop.ReportException(ErrorReport.FromException(e));
                return;
            }
            Drive(r);
        }
        finally
        {
            _scripts.ParserDepth--;
            _running--;
        }

        if (_running == 0 && _finishOwed)
        {
            _finishOwed = false;
            Finish();
        }
    }

    // The document ended inside the parser's run; a host's end steps run scripts, so they wait until the parser has returned.
    private bool _finishOwed;

    private static bool IsParserFailure(Exception e) => e is HtmlLimitExceededException or InvalidOperationException or RecursiveAI.OneHtml.Mutation.DomException;

    private void Drive(ParserResult r)
    {
        for (;;)
        {
            IncrementalParser? parser = _input.ActiveParser;
            bool ranScript = false;
            switch (r.Status)
            {
                case ParserStatus.ScriptReady:
                    _owed++;
                    RunScript(r.Script);
                    ranScript = true;
                    break;
                case ParserStatus.EndOfDocument:
                    _owed = 0;
                    Finish();
                    return;
                case ParserStatus.NeedMoreInput:
                    if (_owed == 0)
                    {
                        return;
                    }
                    break;
                case ParserStatus.EncodingChange:
                    // Only a host that feeds bytes itself gets here; the engine decodes a whole response before parsing (DocumentDecoding).
                    return;
                default:
                    break;
            }
            if (parser is null)
            {
                return;
            }
            ranScript |= !_scripts.PendingParsingBlockingScript.IsNull;
            if (!AwaitBlockingScript(parser))
            {
                return;
            }
            bool pause = ranScript && PauseIsDue(parser);
            if (_owed > 0)
            {
                _owed--;
            }
            try
            {
                // To pause, the script is ended without reading on: a cancelled call leaves the parser usable, and the insertion point
                // is gone, as between two chunks from the network.
                r = parser.Resume(pause ? new CancellationToken(canceled: true) : default);
            }
            catch (OperationCanceledException) when (pause)
            {
                Pause();
                return;
            }
            catch (Exception e) when (IsParserFailure(e))
            {
                _context.Loop.ReportException(ErrorReport.FromException(e));
                return;
            }
        }
    }

    // Only here, after a script and its microtasks and before the next token.
    private bool PauseIsDue(IncrementalParser parser) =>
        parser.ScriptNestingLevel == 1 && _running == 1 && ReferenceEquals(parser, _input.ActiveParser) && !parser.IsScriptCreated
        && _context.Environment.Clock.MonotonicMilliseconds - _runStarted >= PauseAfterMilliseconds
        && !(_context.Loop.Microtasks is MicrotaskQueue queue && queue.IsScriptRunning())
        // Nothing may be drawn before the sheets are here, so there is nothing to make room for.
        && _context.Dom?.CreatedStyles?.HasRenderBlockingStyleSheet != true;

    private void Pause()
    {
        _paused = true;
        _context.Loop.QueueTask(TaskSource.Networking, () =>
        {
            // Not if document.open has taken the document over since.
            if (_paused)
            {
                _paused = false;
                GoOn(() => _input.ActiveParser?.Resume() ?? default);
            }
        });
    }

    // Takes the parser up again where it stopped, then reads the input that arrived meanwhile.
    private void GoOn(Func<ParserResult> first)
    {
        Run(first);
        while (!_waiting && !_paused && _held.Count > 0 && _input.ActiveParser is { } parser)
        {
            var next = _held[0];
            _held.RemoveAt(0);
            Run(() => next(parser));
        }
    }

    // HTML §13.2.6.4.8, script end tag: the microtask checkpoint when no script runs, then "prepare the script element".
    private void RunScript(MutableNode script)
    {
        _context.PerformParserCheckpoint();
        _scripts.Prepare(script);
    }

    // The pending parsing-blocking script is executed once it is ready, in the task that delivers it; false when the parser must wait.
    private bool AwaitBlockingScript(IncrementalParser parser)
    {
        while (!_scripts.PendingParsingBlockingScript.IsNull)
        {
            parser.PendingParsingBlockingScript = true;
            if (!_scripts.IsPendingParsingBlockingScriptReady)
            {
                _waiting = true;
                return false;
            }
            // HTML "execute the pending parsing-blocking script" step: the pending script is set to null before it runs, so a
            // document.write inside it is tokenized at once.
            parser.PendingParsingBlockingScript = false;
            _scripts.ExecutePendingParsingBlockingScript();
        }
        return true;
    }

    private void OnBlockingScriptReady()
    {
        if (_xmlWaiting)
        {
            _xmlWaiting = false;
            StepXml();
            return;
        }

        if (!_waiting)
        {
            return;
        }
        _waiting = false;
        GoOn(() => default);
    }

    private int _ends;

    private void Finish()
    {
        if (Finished is { } custom)
        {
            if (_running > 0)
            {
                _finishOwed = true;
                return;
            }

            custom();
            return;
        }
        // HTML "the end": interactive, deferred scripts, DOMContentLoaded, then complete and load.
        Dom.Document document = _context.DocumentObject!;
        // A document reopened while it still waited to complete ends with the newer parser: one load event.
        int end = ++_ends;
        _context.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            document.UpdateReadiness(DocumentReadyState.Interactive);
            _scripts.DocumentFinishedParsing();
            CompleteAfterDeferredScripts(end);
        });
    }

    /// <summary>
    /// The rest of HTML "the end" for a host that made the document interactive and started the deferred scripts itself:
    /// DOMContentLoaded once those have run, then the load event, each in a task of its own.
    /// </summary>
    internal void CompleteAfterDeferredScripts() => CompleteAfterDeferredScripts(++_ends);

    private void CompleteAfterDeferredScripts(int end)
    {
        MutableDocument doc = _context.Document!;
        Dom.Document document = _context.DocumentObject!;
        _scripts.WhenDeferredScriptsRan(() => _context.Loop.QueueTask(TaskSource.DomManipulation, () =>
        {
            EventDispatcher.Dispatch(new EventTargetRef(doc.Root), new DomEvent("DOMContentLoaded", bubbles: true), doc.EventHooks);
            _context.ContentLoadedDispatched?.Invoke();
            _context.Loop.QueueTask(TaskSource.DomManipulation, () =>
            {
                // HTML "the end": the document waits for everything that delays the load event (an image still loading) before it completes.
                void Complete()
                {
                    if (end != _ends)
                    {
                        return;
                    }

                    document.UpdateReadiness(DocumentReadyState.Complete);
                    _context.LoadFired = true;
                    _context.GlobalEventTarget.DispatchEvent(new DomEvent("load"));
                    _context.LoadEventDispatched?.Invoke();
                    _context.Refresh?.Loaded();
                }

                // What the host holds the load event back for (ScriptingContext.DelayLoadEvent) comes last; what began to delay the event
                // while it was held is waited for again.
                bool hostTold = false;
                void AfterFrames()
                {
                    if (end != _ends)
                    {
                        return;
                    }

                    // A sheet added while the images and frames were waited for.
                    if (_context.Dom?.CreatedStyles is { HasLoadDelayingStyleSheet: true })
                    {
                        AfterScripts();
                        return;
                    }

                    if (!hostTold)
                    {
                        hostTold = true;
                        _context.LoadEventNearing?.Invoke();
                    }

                    if (_context.HasLoadDelays)
                    {
                        _context.WhenNoLoadDelays(() => _context.Loop.QueueTask(TaskSource.DomManipulation, AfterScripts));
                    }
                    else
                    {
                        Complete();
                    }
                }

                // Frames that are loading delay the load event too.
                void AfterImages()
                {
                    if (_context.Navigable is { HasLoadingFrames: true } navigable && ReferenceEquals(navigable.ActiveContext, _context))
                    {
                        navigable.WhenFramesLoaded(() => _context.Loop.QueueTask(TaskSource.DomManipulation, AfterFrames));
                    }
                    else
                    {
                        AfterFrames();
                    }
                }

                void AfterScripts()
                {
                    // A newer end took over (document.open): there is one place to wait for style sheets, and it is the newer one's.
                    if (end != _ends)
                    {
                        return;
                    }

                    // Style sheets and what they import delay the load event.
                    if (_context.Dom?.CreatedStyles is { HasLoadDelayingStyleSheet: true } styles)
                    {
                        styles.WhenNoLoadDelayingStyleSheet(() => _context.Loop.QueueTask(TaskSource.DomManipulation, AfterScripts));
                    }
                    else if (_context.Dom?.Images is { Delays: > 0 } images)
                    {
                        images.WhenNoDelays(() => _context.Loop.QueueTask(TaskSource.DomManipulation, AfterImages));
                    }
                    else
                    {
                        AfterImages();
                    }
                }

                if (_scripts.HasAsapScripts)
                {
                    _scripts.WhenNoAsapScripts(() => _context.Loop.QueueTask(TaskSource.DomManipulation, AfterScripts));
                }
                else
                {
                    AfterScripts();
                }
            });
        }));
    }

    // ---- document.open / write / close (HTML §8.4) ----

    void IDocumentInput.Open() => Open();

    void IDocumentInput.Write(string text, bool lineFeed) => Write(text, lineFeed);

    void IDocumentInput.Close() => Close();

    internal void Write(string text, bool lineFeed)
    {
        // Writing with no insertion point would open the document again and erase it (HTML §8.4.3 document write steps). A script that runs
        // after parsing still expects its page to be there, so the text is dropped instead.
        if (_runningParsed && !_context.Document!.IsXmlDocument)
        {
            _context.Console.Warn("document.write was ignored: the document was parsed before its scripts ran.");
            return;
        }

        if (WaitsBetweenScripts)
        {
            // A script that runs while the parser waits (an async one) writes nothing; any other write replaces the document.
            if (_input.IgnoreDestructiveWritesCounter > 0 || _input.IgnoreOpensDuringUnloadCounter > 0)
            {
                return;
            }
            AbortWaiting();
        }

        _scripts.ParserDepth++;
        try
        {
            ParserResult r = lineFeed ? _input.Writeln(text) : _input.Write(text);
            AfterInsertion(r);
        }
        finally
        {
            _scripts.ParserDepth--;
        }
    }

    internal void Open()
    {
        if (WaitsBetweenScripts && _input.IgnoreOpensDuringUnloadCounter == 0)
        {
            AbortWaiting();
        }
        _input.Open();
    }

    // HTML §13.2.6.4.8: while the parser waits for a parsing-blocking script its nesting level is zero, so a task that writes or opens then
    // finds no insertion point. The parser underneath still counts the script it stopped at, so it is aborted first.
    private bool WaitsBetweenScripts => _waiting && _running == 0;

    // An aborted parser is no longer the active one, so the open steps do not report it: its state is dropped here.
    private void AbortWaiting()
    {
        _input.ActiveParser?.Abort();
        DropStopped();
    }

    // Forgets where the parser stopped and what it held back.
    private void DropStopped()
    {
        _cutOff |= _paused || _waiting;
        _owed = 0;
        _waiting = false;
        _paused = false;
        _held.Clear();
        _scripts.DropPendingParsingBlockingScript();
    }

    internal void Close()
    {
        _scripts.ParserDepth++;
        try
        {
            ParserResult r = _input.Close();
            AfterInsertion(r);
        }
        finally
        {
            _scripts.ParserDepth--;
        }
    }

    // A write can end at a script. With a driver loop already running (the write came from a script it started) the nested script runs
    // here, inside the write; otherwise the write came from a task of its own and the driver takes over.
    private void AfterInsertion(ParserResult r)
    {
        IncrementalParser? parser = _input.ActiveParser;
        while (r.Status == ParserStatus.ScriptReady && parser is not null)
        {
            _owed++;
            RunScript(r.Script);
            if (!_scripts.PendingParsingBlockingScript.IsNull)
            {
                parser.PendingParsingBlockingScript = true;
                if (_running == 0)
                {
                    Drive(default);
                }
                return;
            }
            _owed--;
            r = parser.Resume();
        }
        if (r.Status == ParserStatus.EndOfDocument && _running == 0)
        {
            Finish();
        }
    }

    // HTML §8.4.2 document open steps: a document opened by another one's script gets that document's URL, without its fragment.
    private void TakeUrlOfEntryDocument()
    {
        if (ScriptingContext.Current is not { } entry || ReferenceEquals(entry, _context)
            || Url.UrlParser.Parse(entry.DocumentUrl.AbsoluteUri, null) is not { } url)
        {
            return;
        }

        url.Fragment = null;
        _context.SessionHistory.ReplaceUrl(url);
    }

    private sealed class OpenHost(DocumentParser owner) : DocumentOpenHost
    {
        public override bool IsXmlDocument(MutableDocument document) => document.IsXmlDocument;

        // HTML §8.4.1 document open step 4: a script of another origin may not replace the document.
        public override void CheckSameOrigin(MutableDocument document)
        {
            if (ScriptingContext.Current is { } entry && !OriginAccess.SameOrigin(entry, owner._context))
            {
                throw new Dom.DomException("A document of another origin cannot be opened.", "SecurityError");
            }
        }

        public override void EraseEventListeners(MutableDocument document)
        {
            // HTML §8.4.2 document open, steps 9-10: the document's tree and, as the active document of a window, the window.
            document.EraseAllEventListeners(includeWindow: true);
            owner._context.Dom?.Media?.ListenersErased();
            owner._context.Dom?.InputBridge?.Listen();
            owner._context.OnListenersErased();
        }

        public override void ParserAborted(MutableDocument document, IncrementalParser aborted) => owner.DropStopped();

        public override void Opened(MutableDocument document, IncrementalParser parser)
        {
            // What still waited to complete the old document does so no more: the load event comes when this one is closed.
            owner._ends++;
            owner._context.LoadFired = false;
            // HTML §8.4.2 step 19: update the current document readiness to "loading".
            owner._context.DocumentObject!.UpdateReadiness(DocumentReadyState.Loading);
            owner.TakeUrlOfEntryDocument();
            owner._context.Navigable?.OnDocumentOpened(owner._context);
        }
    }
}
