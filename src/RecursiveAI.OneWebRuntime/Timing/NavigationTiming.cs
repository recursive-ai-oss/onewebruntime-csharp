using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Timing;

// Navigation and Resource Timing (the one document of the environment, and what it fetched). The times are what the engine saw, refined by
// what the host's resolver reports (ResourceResponse.Timing); a document nothing fetched has no fetch times.

public partial class Performance
{
    private PerformanceTiming? _timing;
    private PerformanceNavigation? _navigation;

    /// <summary><c>timing</c> (Navigation Timing §5, obsolete): milliseconds since the Unix epoch.</summary>
    public virtual partial PerformanceTiming Timing => _timing ??= PerformanceTiming.Make(Env);

    /// <summary><c>navigation</c> (Navigation Timing §5, obsolete).</summary>
    public virtual partial PerformanceNavigation Navigation => _navigation ??= PerformanceNavigation.Make(Env);

    /// <summary><c>clearResourceTimings()</c> (Resource Timing §4.1).</summary>
    public virtual partial void ClearResourceTimings()
    {
        DrainResources();
        _buffer.RemoveAll(static e => e is PerformanceResourceTiming and not PerformanceNavigationTiming);
        _resources = 0;
        UpdateResourceRoom();
    }

    /// <summary><c>setResourceTimingBufferSize(maxSize)</c> (Resource Timing §4.1). The default is 250.</summary>
    public virtual partial void SetResourceTimingBufferSize(uint maxSize)
    {
        DrainResources();
        _resourceBufferSize = (int)System.Math.Min(maxSize, int.MaxValue);
        UpdateResourceRoom();
    }
}

public partial class PerformanceResourceTiming
{
    private FetchTimes _times = FetchTimes.None;
    private string _initiator = "other";

    private protected virtual FetchTimes Times => _times;

    internal static PerformanceResourceTiming Make(FetchRecord record, ScriptingContext context)
    {
        var entry = new PerformanceResourceTiming
        {
            _times = FetchTimes.Of(record, context.Environment, context.OriginString, document: false),
            _initiator = record.InitiatorType,
        };
        entry.Init(record.Name!.AbsoluteUri, entry._times.StartTime, entry._times.ResponseEnd - entry._times.StartTime);
        return entry;
    }

    /// <summary>The entry type, <c>resource</c>.</summary>
    public override string EntryType => "resource";

    /// <summary><c>initiatorType</c>.</summary>
    public virtual partial string InitiatorType => _initiator;

    /// <summary><c>deliveryType</c>: the empty string.</summary>
    public virtual partial string DeliveryType => "";

    /// <summary><c>nextHopProtocol</c>: as the host reports it, else empty.</summary>
    public virtual partial string NextHopProtocol => Times.Protocol;

    /// <summary><c>workerStart</c>: 0.</summary>
    public virtual partial double WorkerStart => 0;

    /// <summary><c>redirectStart</c>: 0.</summary>
    public virtual partial double RedirectStart => Times.RedirectStart;

    /// <summary><c>redirectEnd</c>: 0.</summary>
    public virtual partial double RedirectEnd => Times.RedirectEnd;

    /// <summary><c>fetchStart</c>.</summary>
    public virtual partial double FetchStart => Times.FetchStart;

    /// <summary><c>domainLookupStart</c>.</summary>
    public virtual partial double DomainLookupStart => Times.DomainLookupStart;

    /// <summary><c>domainLookupEnd</c>.</summary>
    public virtual partial double DomainLookupEnd => Times.DomainLookupEnd;

    /// <summary><c>connectStart</c>.</summary>
    public virtual partial double ConnectStart => Times.ConnectStart;

    /// <summary><c>connectEnd</c>.</summary>
    public virtual partial double ConnectEnd => Times.ConnectEnd;

    /// <summary><c>secureConnectionStart</c>.</summary>
    public virtual partial double SecureConnectionStart => Times.SecureConnectionStart;

    /// <summary><c>requestStart</c>.</summary>
    public virtual partial double RequestStart => Times.RequestStart;

    /// <summary><c>finalResponseHeadersStart</c>.</summary>
    public virtual partial double FinalResponseHeadersStart => Times.ResponseStart;

    /// <summary><c>firstInterimResponseStart</c>.</summary>
    public virtual partial double FirstInterimResponseStart => 0;

    /// <summary><c>responseStart</c>.</summary>
    public virtual partial double ResponseStart => Times.ResponseStart;

    /// <summary><c>responseEnd</c>.</summary>
    public virtual partial double ResponseEnd => Times.ResponseEnd;

    /// <summary><c>workerRouterEvaluationStart</c>: 0.</summary>
    public virtual partial double WorkerRouterEvaluationStart => 0;

    /// <summary><c>workerCacheLookupStart</c>: 0.</summary>
    public virtual partial double WorkerCacheLookupStart => 0;

    /// <summary><c>workerMatchedRouterSource</c>.</summary>
    public virtual partial string WorkerMatchedRouterSource => "";

    /// <summary><c>workerFinalRouterSource</c>.</summary>
    public virtual partial string WorkerFinalRouterSource => "";

    /// <summary><c>transferSize</c>.</summary>
    public virtual partial ulong TransferSize => Times.TransferSize;

    /// <summary><c>encodedBodySize</c>.</summary>
    public virtual partial ulong EncodedBodySize => Times.EncodedBodySize;

    /// <summary><c>decodedBodySize</c>.</summary>
    public virtual partial ulong DecodedBodySize => Times.DecodedBodySize;

    /// <summary><c>responseStatus</c>.</summary>
    public virtual partial ushort ResponseStatus => Times.Status;

    /// <summary><c>renderBlockingStatus</c>.</summary>
    public virtual partial RenderBlockingStatusType RenderBlockingStatus => RenderBlockingStatusType.NonBlocking;

    /// <summary><c>contentType</c>.</summary>
    public virtual partial string ContentType => Times.ContentType;

    /// <summary><c>contentEncoding</c>.</summary>
    public virtual partial string ContentEncoding => Times.ContentEncoding;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public override object ToJSON() => Attributes();

    private protected virtual Dictionary<string, object?> Attributes() => new()
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
        ["initiatorType"] = InitiatorType,
        ["nextHopProtocol"] = NextHopProtocol,
        ["redirectStart"] = RedirectStart,
        ["redirectEnd"] = RedirectEnd,
        ["fetchStart"] = FetchStart,
        ["domainLookupStart"] = DomainLookupStart,
        ["domainLookupEnd"] = DomainLookupEnd,
        ["connectStart"] = ConnectStart,
        ["connectEnd"] = ConnectEnd,
        ["secureConnectionStart"] = SecureConnectionStart,
        ["requestStart"] = RequestStart,
        ["responseStart"] = ResponseStart,
        ["responseEnd"] = ResponseEnd,
        ["transferSize"] = TransferSize,
        ["encodedBodySize"] = EncodedBodySize,
        ["decodedBodySize"] = DecodedBodySize,
        ["responseStatus"] = ResponseStatus,
        ["contentType"] = ContentType,
    };
}

public partial class PerformanceNavigationTiming
{
    private ScriptingContext? _context;

    internal static PerformanceNavigationTiming Make(ScriptingContext context)
    {
        var entry = new PerformanceNavigationTiming { _context = context };
        entry.Init(context.DocumentObject?.URL ?? "", 0, 0);
        return entry;
    }

    private Document? Doc => _context?.DocumentObject;

    private FetchTimes? _navigationTimes;

    private protected override FetchTimes Times => _navigationTimes ??= TimesOf(_context);

    internal static FetchTimes TimesOf(ScriptingContext? context) => context?.NavigationRecord is { } record
        ? FetchTimes.Of(record, context.Environment, WebContext.OriginOf(record.Url!), document: true)
        : FetchTimes.None;

    /// <summary><c>responseStatus</c>: that of the navigation's response; 200 for a document nothing fetched.</summary>
    public override ushort ResponseStatus => Times == FetchTimes.None ? (ushort)200 : Times.Status;

    /// <summary>The entry type, <c>navigation</c>.</summary>
    public override string EntryType => "navigation";

    /// <summary><c>duration</c>: <c>loadEventEnd</c>.</summary>
    public override double Duration => LoadEventEnd;

    /// <summary><c>initiatorType</c>: <c>navigation</c>.</summary>
    public override string InitiatorType => "navigation";

    /// <summary><c>unloadEventStart</c>: 0.</summary>
    public virtual partial double UnloadEventStart => 0;

    /// <summary><c>unloadEventEnd</c>: 0.</summary>
    public virtual partial double UnloadEventEnd => 0;

    /// <summary><c>domInteractive</c>: when the document became interactive.</summary>
    public virtual partial double DomInteractive => Doc?.DomInteractiveTime ?? 0;

    /// <summary><c>domContentLoadedEventStart</c>: reported as <see cref="DomInteractive"/>.</summary>
    public virtual partial double DomContentLoadedEventStart => DomInteractive;

    /// <summary><c>domContentLoadedEventEnd</c>: reported as <see cref="DomInteractive"/>.</summary>
    public virtual partial double DomContentLoadedEventEnd => DomInteractive;

    /// <summary><c>domComplete</c>: when the document became complete.</summary>
    public virtual partial double DomComplete => Doc?.DomCompleteTime ?? 0;

    /// <summary><c>loadEventStart</c>: reported as <see cref="DomComplete"/>.</summary>
    public virtual partial double LoadEventStart => DomComplete;

    /// <summary><c>loadEventEnd</c>: reported as <see cref="DomComplete"/>.</summary>
    public virtual partial double LoadEventEnd => DomComplete;

    /// <summary><c>type</c>: <c>navigate</c>, <c>reload</c> or <c>back_forward</c>.</summary>
    public virtual partial NavigationTimingType Type => _context?.NavigationType ?? NavigationTimingType.Navigate;

    /// <summary><c>redirectCount</c>: 0 when a redirect from another origin kept it back.</summary>
    public virtual partial ushort RedirectCount => Times.RedirectCount;

    /// <summary><c>criticalCHRestart</c>: 0.</summary>
    public virtual partial double CriticalCHRestart => 0;

    /// <summary><c>notRestoredReasons</c>: null.</summary>
    public virtual partial Html.NotRestoredReasons? NotRestoredReasons => null;

    /// <summary><c>confidence</c>: null.</summary>
    public virtual partial PerformanceTimingConfidence? Confidence => null;

    private protected override Dictionary<string, object?> Attributes()
    {
        Dictionary<string, object?> values = base.Attributes();
        values["unloadEventStart"] = UnloadEventStart;
        values["unloadEventEnd"] = UnloadEventEnd;
        values["domInteractive"] = DomInteractive;
        values["domContentLoadedEventStart"] = DomContentLoadedEventStart;
        values["domContentLoadedEventEnd"] = DomContentLoadedEventEnd;
        values["domComplete"] = DomComplete;
        values["loadEventStart"] = LoadEventStart;
        values["loadEventEnd"] = LoadEventEnd;
        values["type"] = Type.ToIdlString();
        values["redirectCount"] = RedirectCount;
        return values;
    }
}

public partial class PerformanceNavigation
{
    private ScriptingContext? _context;

    internal static PerformanceNavigation Make(ScriptingContext context) => new() { _context = context };

    /// <summary><c>type</c>: <c>TYPE_NAVIGATE</c> (0).</summary>
    public virtual partial ushort Type => _context?.NavigationType switch
    {
        NavigationTimingType.Reload => 1,
        NavigationTimingType.BackForward => 2,
        _ => 0,
    };

    /// <summary><c>redirectCount</c>: 0.</summary>
    public virtual partial ushort RedirectCount => PerformanceNavigationTiming.TimesOf(_context).RedirectCount;

    /// <summary><c>toJSON()</c>.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object?> { ["type"] = Type, ["redirectCount"] = RedirectCount };
}

public partial class PerformanceTiming
{
    private ScriptingContext? _context;

    internal static PerformanceTiming Make(ScriptingContext context) => new() { _context = context };

    // Epoch milliseconds of a time since the origin; 0 while the milestone has not happened.
    private ulong At(double? sinceOrigin) => sinceOrigin is > 0 ? (ulong)(_context!.Environment.TimeOriginEpoch + sinceOrigin.Value) : 0;

    private ulong Origin => (ulong)_context!.Environment.TimeOriginEpoch;

    private FetchTimes? _times;

    private FetchTimes Times => _times ??= PerformanceNavigationTiming.TimesOf(_context);

    // A milestone of the fetch: the time origin when nothing was fetched or the value is kept from the page.
    private ulong Fetched(double sinceOrigin) => (ulong)(_context!.Environment.TimeOriginEpoch + sinceOrigin);

    private ulong Interactive => At(_context!.DocumentObject?.DomInteractiveTime);

    private ulong Complete => At(_context!.DocumentObject?.DomCompleteTime);

    /// <summary><c>navigationStart</c>.</summary>
    public virtual partial ulong NavigationStart => Origin;

    /// <summary><c>unloadEventStart</c>: 0.</summary>
    public virtual partial ulong UnloadEventStart => 0;

    /// <summary><c>unloadEventEnd</c>: 0.</summary>
    public virtual partial ulong UnloadEventEnd => 0;

    /// <summary><c>redirectStart</c>: 0.</summary>
    public virtual partial ulong RedirectStart => Times.RedirectCount > 0 ? Fetched(Times.RedirectStart) : 0;

    /// <summary><c>redirectEnd</c>: 0.</summary>
    public virtual partial ulong RedirectEnd => Times.RedirectCount > 0 ? Fetched(Times.RedirectEnd) : 0;

    /// <summary><c>fetchStart</c>.</summary>
    public virtual partial ulong FetchStart => Fetched(Times.FetchStart);

    /// <summary><c>domainLookupStart</c>.</summary>
    public virtual partial ulong DomainLookupStart => Fetched(Times.DomainLookupStart);

    /// <summary><c>domainLookupEnd</c>.</summary>
    public virtual partial ulong DomainLookupEnd => Fetched(Times.DomainLookupEnd);

    /// <summary><c>connectStart</c>.</summary>
    public virtual partial ulong ConnectStart => Fetched(Times.ConnectStart);

    /// <summary><c>connectEnd</c>.</summary>
    public virtual partial ulong ConnectEnd => Fetched(Times.ConnectEnd);

    /// <summary><c>secureConnectionStart</c>: 0.</summary>
    public virtual partial ulong SecureConnectionStart => Times.SecureConnectionStart > 0 ? Fetched(Times.SecureConnectionStart) : 0;

    /// <summary><c>requestStart</c>.</summary>
    public virtual partial ulong RequestStart => Fetched(Times.RequestStart);

    /// <summary><c>responseStart</c>.</summary>
    public virtual partial ulong ResponseStart => Fetched(Times.ResponseStart);

    /// <summary><c>responseEnd</c>.</summary>
    public virtual partial ulong ResponseEnd => Fetched(Times.ResponseEnd);

    /// <summary><c>domLoading</c>.</summary>
    public virtual partial ulong DomLoading => Fetched(Times.ResponseEnd);

    /// <summary><c>domInteractive</c>.</summary>
    public virtual partial ulong DomInteractive => Interactive;

    /// <summary><c>domContentLoadedEventStart</c>.</summary>
    public virtual partial ulong DomContentLoadedEventStart => Interactive;

    /// <summary><c>domContentLoadedEventEnd</c>.</summary>
    public virtual partial ulong DomContentLoadedEventEnd => Interactive;

    /// <summary><c>domComplete</c>.</summary>
    public virtual partial ulong DomComplete => Complete;

    /// <summary><c>loadEventStart</c>.</summary>
    public virtual partial ulong LoadEventStart => Complete;

    /// <summary><c>loadEventEnd</c>.</summary>
    public virtual partial ulong LoadEventEnd => Complete;

    /// <summary><c>toJSON()</c>: the milestones as an object.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object?>
    {
        ["navigationStart"] = NavigationStart,
        ["unloadEventStart"] = UnloadEventStart,
        ["unloadEventEnd"] = UnloadEventEnd,
        ["redirectStart"] = RedirectStart,
        ["redirectEnd"] = RedirectEnd,
        ["fetchStart"] = FetchStart,
        ["domainLookupStart"] = DomainLookupStart,
        ["domainLookupEnd"] = DomainLookupEnd,
        ["connectStart"] = ConnectStart,
        ["connectEnd"] = ConnectEnd,
        ["secureConnectionStart"] = SecureConnectionStart,
        ["requestStart"] = RequestStart,
        ["responseStart"] = ResponseStart,
        ["responseEnd"] = ResponseEnd,
        ["domLoading"] = DomLoading,
        ["domInteractive"] = DomInteractive,
        ["domContentLoadedEventStart"] = DomContentLoadedEventStart,
        ["domContentLoadedEventEnd"] = DomContentLoadedEventEnd,
        ["domComplete"] = DomComplete,
        ["loadEventStart"] = LoadEventStart,
        ["loadEventEnd"] = LoadEventEnd,
    };
}
