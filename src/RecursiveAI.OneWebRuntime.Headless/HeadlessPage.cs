using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OneRender;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using DomEvent = RecursiveAI.OneHtml.Events.DomEvent;
using EventDispatcher = RecursiveAI.OneHtml.Events.EventDispatcher;
using RecursiveAI.OneHtml.Mutation;
using WebDocument = RecursiveAI.OneWebRuntime.Dom.Document;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>Why a run of a <see cref="HeadlessPage"/> returned.</summary>
public enum StopReason
{
    /// <summary>Nothing is left to do: no task, timer, frame callback, running animation or request waits.</summary>
    Idle,
    /// <summary>The caller's condition became true.</summary>
    Condition,
    /// <summary>The step budget ran out: the page keeps producing work (a loop of timers, a promise chain). The page is left as it was.</summary>
    StepBudget,
    /// <summary>The virtual time limit passed with work still waiting (an interval, an endless animation).</summary>
    TimeLimit,
    /// <summary>The resolver did not answer within <see cref="HeadlessOptions.ResolverWaitMilliseconds"/>.</summary>
    Stalled,
}

/// <summary>The outcome of a run.</summary>
/// <param name="Reason">Why the run returned.</param>
/// <param name="Steps">Steps taken in this run.</param>
/// <param name="ElapsedMilliseconds">Virtual time that passed in this run.</param>
public readonly record struct RunResult(StopReason Reason, long Steps, double ElapsedMilliseconds);

/// <summary>
/// A document loaded into a live page and run deterministically: the document's scripts on OneWebRuntime's HTML event loop, a OneRender
/// page over the same document for layout, painting and input, and a clock the caller drives. Nothing here reads real time or touches the
/// network: every request goes through the resolver.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> A page belongs to the thread that loaded it; every member is called from that thread. Tasks, timers, frames
/// and C# continuations run only inside <see cref="RunUntilIdle"/>, <see cref="RunUntil"/>, <see cref="AdvanceTime"/> and
/// <see cref="Load"/>, never between calls.</para>
/// <para><b>Time.</b> The clock moves only to the next thing that is due: the next timer or the next rendering opportunity, whichever
/// comes first (a timer due at the same instant runs first). Rendering opportunities come every <see cref="HeadlessOptions.FrameIntervalMilliseconds"/>
/// while a frame callback waits, an animation runs or the document changed since the last one.</para>
/// <para><b>Document loading</b> (HTML §8.4, with the deviations in <c>docs/headless.md</c>): <c>readystatechange</c> to
/// <c>interactive</c>, deferred and module scripts, <c>DOMContentLoaded</c>, then <c>readystatechange</c> to <c>complete</c> and <c>load</c>
/// at the window, once every request the page made has been answered. Timers do not delay <c>load</c>.</para>
/// </remarks>
public sealed class HeadlessPage : IDisposable
{
    private readonly HeadlessOptions _options;
    private readonly ManualSynchronizationContext _sync = new();
    private readonly TrackingResolver _resolver;
    private readonly ScriptingContext _context;
    private readonly InteractivePage? _view;
    private readonly FontFaceSet _fonts = new();
    private readonly RecordingConsole? _recording;
    private double _lastFrameAt = double.NegativeInfinity;
    private bool _frameOwed;
    private bool _resizePending;
    private bool _loaded;

    private HeadlessPage(Uri url, HeadlessOptions options, string html)
    {
        _options = options;
        Url = url;
        Clock = options.Clock ?? new ManualClock(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero));
        _recording = options.Console is null ? new RecordingConsole() : null;
        _resolver = new TrackingResolver(options.Resolver, _sync);
        var host = new WebHost
        {
            Resolver = _resolver,
            Clock = Clock,
            Scheduler = Clock,
            SynchronizationContext = _sync,
            Console = options.Console ?? _recording!,
        };
        Document = MutableDocument.Parse(html);
        _context = new ScriptingContext(host, url, Document);
        var pageOptions = new HtmlPageOptions(options.Fonts ?? FontProviders.CreateDefault())
        {
            ViewportWidth = options.Width,
            ViewportHeight = options.Height,
            DevicePixelRatio = options.DevicePixelRatio,
            BaseUrl = url.AbsoluteUri,
            StylesheetBytes = LoadSync,
        };
        _view = InteractivePage.Create(Document, pageOptions);
        _context.Loop.AddRenderingStep(new Step(RenderingStepKind.Resize, _ => RunResizeSteps()));
        _context.Loop.AddRenderingStep(new Step(RenderingStepKind.Animations, t => _view.Advance(t)));
        _context.Loop.AddRenderingStep(new Step(RenderingStepKind.StyleAndLayout, _ => _view.Flush()));
        _context.Loop.AddRenderingStep(new Step(RenderingStepKind.Paint, _ =>
        {
            if (_loaded)
            {
                _fonts.MarkLoaded();
            }
        }));
    }

    /// <summary>The address the document was loaded from.</summary>
    public Uri Url { get; }

    /// <summary>The clock and scheduler the page runs on.</summary>
    public ManualClock Clock { get; }

    /// <summary>The document's mutable tree: the OneHtml layer under the DOM objects.</summary>
    public MutableDocument Document { get; }

    /// <summary>The script environment: the event loop, the realm, the window. Use it to run script or reach the engine.</summary>
    public ScriptingContext Script => _context;

    /// <summary>The C# <c>Document</c> object, the one script sees as <c>document</c>. Event-loop thread only.</summary>
    public WebDocument DomDocument => _context.DocumentObject!;

    /// <summary>The live OneRender page over the document: layout, hit testing, input and painting.</summary>
    public InteractivePage View => _view!;

    /// <summary>The page's <c>document.fonts</c> as far as the host reports it.</summary>
    public FontFaceSet Fonts => _fonts;

    /// <summary>Console messages written so far when the options named no sink; empty otherwise.</summary>
    public IReadOnlyList<ConsoleMessage> Console => _recording?.Messages ?? [];

    /// <summary>Errors that reached the global scope as uncaught exceptions, in order, as the text the console got.</summary>
    public IReadOnlyList<ErrorReport> UncaughtErrors => _uncaught;

    private readonly List<ErrorReport> _uncaught = [];

    /// <summary>The viewport width in CSS pixels.</summary>
    public double Width => _view!.ViewportWidth;

    /// <summary>The viewport height in CSS pixels.</summary>
    public double Height => _view!.ViewportHeight;

    /// <summary>True while the root element has the <c>reftest-wait</c> class (the reftest convention for "not ready to be compared yet").</summary>
    public bool ReftestWaiting
    {
        get
        {
            MutableNode root = Document.DocumentElement;
            return !root.IsNull && (root.GetAttribute("class") ?? "").Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries).AsSpan().Contains("reftest-wait");
        }
    }

    /// <summary>
    /// Loads the document at <paramref name="url"/> through the resolver and runs it until its <c>load</c> event has been dispatched
    /// (see the type's remarks). Timers, frames and animations are not run further: call <see cref="RunUntilIdle"/>.
    /// </summary>
    /// <param name="url">An absolute URL.</param>
    /// <param name="options">How to run the page.</param>
    /// <param name="cancellationToken">Stops waiting for the resolver.</param>
    /// <exception cref="ResourceResolverException">The resolver failed the request for the document or answered with a status of 400 or more.</exception>
    /// <exception cref="ArgumentException"><paramref name="url"/> is not absolute.</exception>
    public static HeadlessPage Load(Uri url, HeadlessOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(options);
        if (!url.IsAbsoluteUri)
        {
            throw new ArgumentException("The document's address must be absolute.", nameof(url));
        }
        using ResourceResponse response = options.Resolver.FetchAsync(new ResourceRequest(url, ResourceKind.Document) { Mode = "navigate" }, cancellationToken).AsTask().GetAwaiter().GetResult();
        if (response.Status >= 400)
        {
            throw new ResourceResolverException("The document " + url.AbsoluteUri + " answered " + response.Status.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }
        using var buffer = new MemoryStream();
        response.Body.CopyTo(buffer);
        // Byte order mark, else UTF-8: legacy encodings are a documented deviation.
        byte[] bytes = buffer.ToArray();
        int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        string html = System.Text.Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip);
        var page = new HeadlessPage(url, options, html);
        try
        {
            page.RunLoad(cancellationToken);
        }
        catch
        {
            page.Dispose();
            throw;
        }
        return page;
    }

    // ---- loading (HTML §8.4) ----

    private void RunLoad(CancellationToken ct)
    {
        ScriptingContext context = _context;
        context.Loop.ExceptionObserver = _uncaught.Add;
        int n = 0;
        foreach (string init in _options.InitScripts)
        {
            string source = init;
            string name = "init-" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".js";
            OnLoop(() => context.RunClassicScript(source, name));
        }
        // The whole document is parsed before its first script runs (the incremental parser is not wired in yet), so each script
        // is prepared in tree order as the parser would at its end tag (HTML §13.2.6.4.7).
        ScriptElements scripts = context.Scripts!;
        var list = new List<MutableNode>();
        CollectScripts(Document.Root, list);
        bool ready = false;
        scripts.ParsingBlockingScriptReady += _ => ready = true;
        foreach (MutableNode script in list)
        {
            scripts.MarkParserInserted(script);
            ready = false;
            OnLoop(() => scripts.Prepare(script));
            if (!scripts.PendingParsingBlockingScript.IsNull)
            {
                // The parser is blocked until the script is fetched; nothing else of the page runs a clock tick meanwhile.
                Drain(() => ready, ct);
                OnLoop(scripts.ExecutePendingParsingBlockingScript);
            }
        }
        WebDocument doc = context.DocumentObject!;
        OnLoop(() => doc.UpdateReadiness(DocumentReadyState.Interactive));
        OnLoop(scripts.DocumentFinishedParsing);
        Drain(null, ct);
        OnLoop(() => EventDispatcher.Dispatch(new EventTargetRef(Document.Root), new DomEvent("DOMContentLoaded", bubbles: true), Document.EventHooks));
        Drain(null, ct);
        OnLoop(() =>
        {
            doc.UpdateReadiness(DocumentReadyState.Complete);
            context.GlobalEventTarget.DispatchEvent(new DomEvent("load"));
        });
        Drain(null, ct);
        _loaded = true;
        _frameOwed = true;
    }

    private static void CollectScripts(MutableNode node, List<MutableNode> into)
    {
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.LocalName == "script" && c.Namespace == ElementNamespace.Html)
            {
                into.Add(c);
            }
            CollectScripts(c, into);
        }
    }

    // Style sheets are read while the renderer builds its page, a synchronous step; the answer comes from the resolver.
    private byte[]? LoadSync(string url)
    {
        if (!Uri.TryCreate(new Uri(Url, url).AbsoluteUri, UriKind.Absolute, out Uri? abs))
        {
            return null;
        }
        try
        {
            using ResourceResponse r = _options.Resolver.FetchAsync(new ResourceRequest(abs, ResourceKind.Style), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            if (r.Status >= 400)
            {
                return null;
            }
            using var ms = new MemoryStream();
            r.Body.CopyTo(ms);
            return ms.ToArray();
        }
        catch (ResourceResolverException)
        {
            return null;
        }
    }

    // ---- running ----

    /// <summary>
    /// Runs the page until nothing is left to do: tasks, timers, frame callbacks, animations and resolver requests, in the order of the
    /// HTML event loop, moving the clock from one due event to the next. Returns why it stopped.
    /// </summary>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    /// <param name="cancellationToken">Stops waiting for the resolver.</param>
    public RunResult RunUntilIdle(double maxVirtualMilliseconds = 30_000, CancellationToken cancellationToken = default) =>
        Run(null, maxVirtualMilliseconds, cancellationToken);

    /// <summary>Runs as <see cref="RunUntilIdle"/> but returns as soon as <paramref name="condition"/> is true, checked after every step.</summary>
    /// <param name="condition">Called on the page's thread between steps.</param>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    /// <param name="cancellationToken">Stops waiting for the resolver.</param>
    public RunResult RunUntil(Func<bool> condition, double maxVirtualMilliseconds = 30_000, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Run(condition, maxVirtualMilliseconds, cancellationToken);
    }

    /// <summary>
    /// Runs until the root element has no <c>reftest-wait</c> class, then through one more rendering update, as the reftest convention
    /// asks; the page is then ready to <see cref="Capture"/>. A page that never had the class gets the one rendering update only.
    /// </summary>
    /// <param name="maxVirtualMilliseconds">The most virtual time the run may pass; default 30 seconds.</param>
    /// <param name="cancellationToken">Stops waiting for the resolver.</param>
    public RunResult RunUntilReftestReady(double maxVirtualMilliseconds = 30_000, CancellationToken cancellationToken = default)
    {
        RunResult result = Run(() => !ReftestWaiting, maxVirtualMilliseconds, cancellationToken);
        if (result.Reason is StopReason.Condition or StopReason.Idle && !ReftestWaiting)
        {
            RenderingUpdate();
            Drain(null, cancellationToken);
            return result with { Reason = StopReason.Condition };
        }
        return result;
    }

    /// <summary>Moves the clock forward by <paramref name="milliseconds"/> of virtual time, running everything that comes due, then stops even if work remains.</summary>
    /// <param name="milliseconds">Virtual milliseconds, at least zero.</param>
    /// <param name="cancellationToken">Stops waiting for the resolver.</param>
    public RunResult AdvanceTime(double milliseconds, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        return Run(null, milliseconds, cancellationToken, exactTime: true);
    }

    /// <summary>Runs one rendering update now (HTML §8.1.7.3 "update the rendering") at the clock's current time, with the tasks and microtasks it queues.</summary>
    public void RenderingUpdate()
    {
        _lastFrameAt = Clock.MonotonicMilliseconds;
        _frameOwed = false;
        if (Clock.HasPendingFrames)
        {
            Clock.RunFrame();
        }
        else
        {
            _context.Loop.RenderingOpportunity(_lastFrameAt);
        }
        Drain(null, CancellationToken.None);
    }

    /// <summary>Resizes the viewport. The page sees the new size at its next rendering update, which fires <c>resize</c> at the window (HTML §8.1.7.3 "run the resize steps").</summary>
    /// <param name="width">CSS pixels, at least 1.</param>
    /// <param name="height">CSS pixels, at least 1.</param>
    public void Resize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        _view!.Resize(width, height);
        _resizePending = true;
        _frameOwed = true;
    }

    private void RunResizeSteps()
    {
        if (_resizePending)
        {
            _resizePending = false;
            _context.GlobalEventTarget.DispatchEvent(new DomEvent("resize"));
        }
    }

    private bool NeedsFrame() => _loaded && (_frameOwed || _view!.IsAnimating || _view.HasPendingChanges);

    private RunResult Run(Func<bool>? condition, double maxMs, CancellationToken ct, bool exactTime = false)
    {
        double start = Clock.MonotonicMilliseconds;
        double limit = start + maxMs;
        long steps = 0;
        long budget = _options.StepBudget;
        double interval = _options.FrameIntervalMilliseconds;
        while (true)
        {
            while (_sync.RunNext())
            {
                if (++steps > budget)
                {
                    return new RunResult(StopReason.StepBudget, steps, Clock.MonotonicMilliseconds - start);
                }
            }
            if (condition?.Invoke() == true)
            {
                return new RunResult(StopReason.Condition, steps, Clock.MonotonicMilliseconds - start);
            }
            if (_resolver.InFlight > 0)
            {
                if (!_resolver.WaitForAnswer(_sync, _options.ResolverWaitMilliseconds, ct))
                {
                    return new RunResult(StopReason.Stalled, steps, Clock.MonotonicMilliseconds - start);
                }
                continue;
            }
            double now = Clock.MonotonicMilliseconds;
            double timerAt = Clock.NextTimerDue ?? double.PositiveInfinity;
            double frameAt = double.PositiveInfinity;
            if (Clock.HasPendingFrames || NeedsFrame())
            {
                // The next refresh boundary after the last frame that is not in the past.
                double after = Math.Max(now, _lastFrameAt + interval);
                frameAt = Math.Ceiling(after / interval - 1e-9) * interval;
            }
            double next = Math.Min(timerAt, frameAt);
            if (double.IsPositiveInfinity(next) || next > limit)
            {
                StopReason reason = double.IsPositiveInfinity(next) && !exactTime ? StopReason.Idle : StopReason.TimeLimit;
                if (exactTime && limit > now)
                {
                    Clock.Advance(TimeSpan.FromMilliseconds(limit - now));
                    while (_sync.RunNext())
                    {
                        steps++;
                    }
                }
                return new RunResult(reason, steps, Clock.MonotonicMilliseconds - start);
            }
            if (++steps > budget)
            {
                return new RunResult(StopReason.StepBudget, steps, Clock.MonotonicMilliseconds - start);
            }
            // Timers due at or before the instant run first (their tasks are queued ahead of the rendering task); then the frame.
            Clock.Advance(TimeSpan.FromMilliseconds(Math.Max(0, next - now)));
            if (frameAt <= next)
            {
                RenderingUpdateAt(next);
            }
        }
    }

    private void RenderingUpdateAt(double at)
    {
        _lastFrameAt = at;
        _frameOwed = false;
        if (Clock.HasPendingFrames)
        {
            Clock.RunFrame();
        }
        else
        {
            _context.Loop.RenderingOpportunity(at);
        }
    }

    // Runs what is queued, waiting for requests in flight, without moving the clock.
    private void Drain(Func<bool>? until, CancellationToken ct)
    {
        while (true)
        {
            while (_sync.RunNext())
            {
            }
            if (until?.Invoke() == true)
            {
                return;
            }
            if (_resolver.InFlight == 0)
            {
                if (until is not null)
                {
                    throw new InvalidOperationException("The document's script never became ready.");
                }
                return;
            }
            if (!_resolver.WaitForAnswer(_sync, _options.ResolverWaitMilliseconds, ct))
            {
                throw new TimeoutException("The resolver did not answer.");
            }
        }
    }

    private void OnLoop(Action steps)
    {
        _context.Loop.QueueTask(TaskSource.DomManipulation, steps);
        while (_sync.RunNext())
        {
        }
    }

    // ---- capture ----

    /// <summary>Brings the page's layout up to date and paints it into a display list, for any rasterizer.</summary>
    /// <param name="cancellationToken">Stops painting.</param>
    public DisplayList Paint(CancellationToken cancellationToken = default)
    {
        _view!.Flush(cancellationToken);
        var list = new DisplayList();
        _view.Page.Paint(list, null, cancellationToken);
        return list;
    }

    /// <summary>The page as pixels at the viewport size and device pixel ratio, on a white background, as the renderer paints it.</summary>
    /// <param name="cancellationToken">Stops painting.</param>
    public RgbaImage Capture(CancellationToken cancellationToken = default)
    {
        DisplayList list = Paint(cancellationToken);
        double dpr = _view!.DevicePixelRatio;
        int w = (int)Math.Ceiling(_view.ViewportWidth * dpr);
        int h = (int)Math.Ceiling(_view.ViewportHeight * dpr);
        return DisplayListRasterizer.Render(list, w, h, new RasterOptions { DevicePixelRatio = (float)dpr, Background = PaintColor.White }, cancellationToken);
    }

    /// <summary>Releases the page's script environment and resolver tracking.</summary>
    public void Dispose() => _resolver.Dispose();

    private sealed class Step(RenderingStepKind kind, Action<double> run) : IRenderingStep
    {
        public RenderingStepKind Kind => kind;

        public void Run(double timestamp) => run(timestamp);
    }

    // Counts requests the page has made and not had answered, and delivers each answer through the page's context, so the answer and
    // the engine's continuation arrive in order on the page's thread and a run knows when it is waiting.
    private sealed class TrackingResolver(IResourceResolver inner, ManualSynchronizationContext sync) : IResourceResolver, IDisposable
    {
        private readonly SemaphoreSlim _wake = new(0);
        private int _inFlight;

        public int InFlight => Volatile.Read(ref _inFlight);

        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _inFlight);
            var tcs = new TaskCompletionSource<ResourceResponse>();
            _ = Forward(request, tcs, cancellationToken);
            return new ValueTask<ResourceResponse>(tcs.Task);
        }

        private async Task Forward(ResourceRequest request, TaskCompletionSource<ResourceResponse> tcs, CancellationToken ct)
        {
            ResourceResponse? response = null;
            Exception? error = null;
            try
            {
                response = await inner.FetchAsync(request, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                error = e;
            }
            sync.Post(_ =>
            {
                if (error is not null)
                {
                    tcs.SetException(error);
                }
                else
                {
                    tcs.SetResult(response!);
                }
                Interlocked.Decrement(ref _inFlight);
            }, null);
            _wake.Release();
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

        // Blocks until an answer has been posted to the page's context (or the guard time passes). The answer sits in the context's
        // queue when this returns true.
        public bool WaitForAnswer(ManualSynchronizationContext context, int milliseconds, CancellationToken ct)
        {
            if (context.Pending > 0)
            {
                return true;
            }
            return _wake.Wait(milliseconds, ct);
        }

        public void Dispose() => _wake.Dispose();
    }
}
