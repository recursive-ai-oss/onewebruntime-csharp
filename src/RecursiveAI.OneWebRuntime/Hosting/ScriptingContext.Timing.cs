using System;
using System.Collections.Concurrent;
using System.Threading;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Timing;

namespace RecursiveAI.OneWebRuntime.Hosting;

// What Navigation Timing and Resource Timing are made from. Fetches end on any thread and are turned into entries on the loop, when the
// page reads the timeline or, if it watches for them, from a task.
public sealed partial class ScriptingContext
{
    private int _drainQueued;

    private RenderingTimeline? _rendering;

    internal RenderingTimeline Rendering => _rendering ??= new RenderingTimeline(this);

    // A node is about to be released.
    internal void ForgetRendered(ulong key) => _rendering?.Forget(key);

    /// <summary>A task of the loop took longer than a long task may (Long Tasks §1: 50 ms).</summary>
    internal void LongTask(double startedAt, double duration) =>
        GlobalPerformance.AddRenderingEntry(PerformanceLongTaskTiming.Make(Environment.RelativeToOrigin(startedAt), duration));

    internal ConcurrentQueue<FetchRecord> FinishedFetches { get; } = new();

    /// <summary>A resource observer exists: each finished fetch posts its entry.</summary>
    internal volatile bool ResourcesObserved;

    /// <summary>How many more resource entries the buffer takes; more waiting than that have to be looked at, for the full-buffer event.</summary>
    internal volatile int ResourceRoom = Timing.Performance.DefaultResourceBufferSize;

    /// <summary>The fetch of this document, when a navigation made it.</summary>
    internal FetchRecord? NavigationRecord { get; private set; }

    internal NavigationTimingType NavigationType { get; private set; } = NavigationTimingType.Navigate;

    /// <summary>Called for a document that was navigated to, before anything in it has run.</summary>
    internal void NavigatedBy(FetchRecord? record, NavigationTimingType type)
    {
        NavigationType = type;
        if (record is { Done: true })
        {
            NavigationRecord = record;
            Environment.StartNavigationAt(record.Start);
        }
    }

    // The addresses asked for through the engine, and those a host reported: one fetch makes one entry whichever of the two saw it first.
    private readonly ConcurrentDictionary<string, bool> _fetched = new(StringComparer.Ordinal);

    // Bounded: a page that polls under ever new addresses is not to grow this for as long as it lives.
    private const int MaxRemembered = 8192;

    private int _remembered;

    internal void AskedFor(Uri url)
    {
        if (Volatile.Read(ref _remembered) < MaxRemembered && _fetched.TryAdd(url.AbsoluteUri, false))
        {
            Interlocked.Increment(ref _remembered);
        }
    }

    /// <summary>
    /// Adds the Resource Timing entry of a fetch the host made for this document without the engine asking for it: a picture or a CSS
    /// <c>url()</c> file the layout read from the host, a font or a style sheet. The entry is treated like any other, with
    /// <c>Timing-Allow-Origin</c> and the buffer size. Nothing is added for an address the engine has asked for itself or that was reported before,
    /// or for one that is not HTTP or HTTPS.
    /// </summary>
    /// <param name="request">The request: its URL, mode, kind and <see cref="ResourceRequest.InitiatorType"/>.</param>
    /// <param name="response">The response: status, headers, final URL and <see cref="ResourceResponse.Timing"/>. Its body is not read.</param>
    /// <param name="age">How long ago the request began, on any clock; the offsets of <see cref="ResourceResponse.Timing"/> count from that moment.</param>
    /// <param name="bodySize">The bytes of the body with its content coding undone.</param>
    /// <remarks>Threading: any thread. Without <see cref="ResourceResponse.Timing"/> the response is taken to have ended with this call.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="age"/> or <paramref name="bodySize"/> is negative.</exception>
    public void ReportResourceTiming(ResourceRequest request, ResourceResponse response, TimeSpan age, long bodySize)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentOutOfRangeException.ThrowIfLessThan(age, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(bodySize);
        if (request.Url.Scheme is not ("http" or "https") || !_fetched.TryAdd(request.Url.AbsoluteUri, true))
        {
            return;
        }

        double now = Environment.Clock.MonotonicMilliseconds;
        var record = new FetchRecord { ByHost = true };
        record.Begin(request, now - age.TotalMilliseconds);
        record.Respond(response, now);
        record.Finish(now, bodySize);
        Enqueue(record);
    }

    // What the renderer read for this document, followed hop by hop: one entry under the address first asked for.
    private void ReportRendererRead(FetchRecord record, long bodySize)
    {
        if (record.Name!.Scheme is not ("http" or "https") || !_fetched.TryAdd(record.Name.AbsoluteUri, true))
        {
            return;
        }

        record.Finish(Environment.Clock.MonotonicMilliseconds, bodySize);
        Enqueue(record);
    }

    private void ResourceFinished(FetchRecord record)
    {
        // The engine's own load of a picture, sheet or font the host has reported already is the same load to the page.
        if (record.InitiatorType is not ("img" or "css" or "link") || !_fetched.TryGetValue(record.Name!.AbsoluteUri, out bool reported) || !reported)
        {
            Enqueue(record);
        }
    }

    private void Enqueue(FetchRecord record)
    {
        FinishedFetches.Enqueue(record);
        if ((ResourcesObserved || FinishedFetches.Count > ResourceRoom) && Interlocked.Exchange(ref _drainQueued, 1) == 0)
        {
            Loop.QueueTask(TaskSource.Miscellaneous, () =>
            {
                Volatile.Write(ref _drainQueued, 0);
                GlobalPerformance.DrainResources();
            });
        }
    }
}
