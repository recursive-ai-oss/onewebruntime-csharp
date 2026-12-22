using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Timing;

// Navigation and Resource Timing, for the one document of the environment. The host resolver does not report network phases, so the
// fetch milestones are the time origin (0); the document milestones are the moments its readiness changed. No resource entries are
// produced.

public partial class Performance
{
    private PerformanceTiming? _timing;
    private PerformanceNavigation? _navigation;

    /// <summary><c>timing</c> (Navigation Timing §5, obsolete): milliseconds since the Unix epoch.</summary>
    public virtual partial PerformanceTiming Timing => _timing ??= PerformanceTiming.Make(Env);

    /// <summary><c>navigation</c> (Navigation Timing §5, obsolete).</summary>
    public virtual partial PerformanceNavigation Navigation => _navigation ??= PerformanceNavigation.Make();

    /// <summary><c>clearResourceTimings()</c>: there are no resource entries.</summary>
    public virtual partial void ClearResourceTimings()
    {
    }

    /// <summary><c>setResourceTimingBufferSize(maxSize)</c>: there are no resource entries.</summary>
    public virtual partial void SetResourceTimingBufferSize(uint maxSize)
    {
    }
}

public partial class PerformanceResourceTiming
{
    /// <summary>The entry type, <c>resource</c>.</summary>
    public override string EntryType => "resource";

    /// <summary><c>initiatorType</c>.</summary>
    public virtual partial string InitiatorType => "other";

    /// <summary><c>deliveryType</c>: the empty string.</summary>
    public virtual partial string DeliveryType => "";

    /// <summary><c>nextHopProtocol</c>: unknown to the host.</summary>
    public virtual partial string NextHopProtocol => "";

    /// <summary><c>workerStart</c>: 0.</summary>
    public virtual partial double WorkerStart => 0;

    /// <summary><c>redirectStart</c>: 0.</summary>
    public virtual partial double RedirectStart => 0;

    /// <summary><c>redirectEnd</c>: 0.</summary>
    public virtual partial double RedirectEnd => 0;

    /// <summary><c>fetchStart</c>.</summary>
    public virtual partial double FetchStart => 0;

    /// <summary><c>domainLookupStart</c>.</summary>
    public virtual partial double DomainLookupStart => 0;

    /// <summary><c>domainLookupEnd</c>.</summary>
    public virtual partial double DomainLookupEnd => 0;

    /// <summary><c>connectStart</c>.</summary>
    public virtual partial double ConnectStart => 0;

    /// <summary><c>connectEnd</c>.</summary>
    public virtual partial double ConnectEnd => 0;

    /// <summary><c>secureConnectionStart</c>.</summary>
    public virtual partial double SecureConnectionStart => 0;

    /// <summary><c>requestStart</c>.</summary>
    public virtual partial double RequestStart => 0;

    /// <summary><c>finalResponseHeadersStart</c>.</summary>
    public virtual partial double FinalResponseHeadersStart => 0;

    /// <summary><c>firstInterimResponseStart</c>.</summary>
    public virtual partial double FirstInterimResponseStart => 0;

    /// <summary><c>responseStart</c>.</summary>
    public virtual partial double ResponseStart => 0;

    /// <summary><c>responseEnd</c>.</summary>
    public virtual partial double ResponseEnd => 0;

    /// <summary><c>workerRouterEvaluationStart</c>: 0.</summary>
    public virtual partial double WorkerRouterEvaluationStart => 0;

    /// <summary><c>workerCacheLookupStart</c>: 0.</summary>
    public virtual partial double WorkerCacheLookupStart => 0;

    /// <summary><c>workerMatchedRouterSource</c>.</summary>
    public virtual partial string WorkerMatchedRouterSource => "";

    /// <summary><c>workerFinalRouterSource</c>.</summary>
    public virtual partial string WorkerFinalRouterSource => "";

    /// <summary><c>transferSize</c>: unknown.</summary>
    public virtual partial ulong TransferSize => 0;

    /// <summary><c>encodedBodySize</c>: unknown.</summary>
    public virtual partial ulong EncodedBodySize => 0;

    /// <summary><c>decodedBodySize</c>: unknown.</summary>
    public virtual partial ulong DecodedBodySize => 0;

    /// <summary><c>responseStatus</c>.</summary>
    public virtual partial ushort ResponseStatus => 200;

    /// <summary><c>renderBlockingStatus</c>.</summary>
    public virtual partial RenderBlockingStatusType RenderBlockingStatus => RenderBlockingStatusType.NonBlocking;

    /// <summary><c>contentType</c>.</summary>
    public virtual partial string ContentType => "";

    /// <summary><c>contentEncoding</c>.</summary>
    public virtual partial string ContentEncoding => "";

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

    /// <summary><c>type</c>: <c>navigate</c>.</summary>
    public virtual partial NavigationTimingType Type => NavigationTimingType.Navigate;

    /// <summary><c>redirectCount</c>: 0.</summary>
    public virtual partial ushort RedirectCount => 0;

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
    internal static PerformanceNavigation Make() => new();

    /// <summary><c>type</c>: <c>TYPE_NAVIGATE</c> (0).</summary>
    public virtual partial ushort Type => 0;

    /// <summary><c>redirectCount</c>: 0.</summary>
    public virtual partial ushort RedirectCount => 0;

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

    private ulong Interactive => At(_context!.DocumentObject?.DomInteractiveTime);

    private ulong Complete => At(_context!.DocumentObject?.DomCompleteTime);

    /// <summary><c>navigationStart</c>.</summary>
    public virtual partial ulong NavigationStart => Origin;

    /// <summary><c>unloadEventStart</c>: 0.</summary>
    public virtual partial ulong UnloadEventStart => 0;

    /// <summary><c>unloadEventEnd</c>: 0.</summary>
    public virtual partial ulong UnloadEventEnd => 0;

    /// <summary><c>redirectStart</c>: 0.</summary>
    public virtual partial ulong RedirectStart => 0;

    /// <summary><c>redirectEnd</c>: 0.</summary>
    public virtual partial ulong RedirectEnd => 0;

    /// <summary><c>fetchStart</c>.</summary>
    public virtual partial ulong FetchStart => Origin;

    /// <summary><c>domainLookupStart</c>.</summary>
    public virtual partial ulong DomainLookupStart => Origin;

    /// <summary><c>domainLookupEnd</c>.</summary>
    public virtual partial ulong DomainLookupEnd => Origin;

    /// <summary><c>connectStart</c>.</summary>
    public virtual partial ulong ConnectStart => Origin;

    /// <summary><c>connectEnd</c>.</summary>
    public virtual partial ulong ConnectEnd => Origin;

    /// <summary><c>secureConnectionStart</c>: 0.</summary>
    public virtual partial ulong SecureConnectionStart => 0;

    /// <summary><c>requestStart</c>.</summary>
    public virtual partial ulong RequestStart => Origin;

    /// <summary><c>responseStart</c>.</summary>
    public virtual partial ulong ResponseStart => Origin;

    /// <summary><c>responseEnd</c>.</summary>
    public virtual partial ulong ResponseEnd => Origin;

    /// <summary><c>domLoading</c>.</summary>
    public virtual partial ulong DomLoading => Origin;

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
        ["fetchStart"] = FetchStart,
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
