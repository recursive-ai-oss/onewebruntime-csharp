using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Timing;

/// <summary>
/// <c>Performance</c> (High Resolution Time §5, Performance Timeline §4, User Timing §2.1): a monotonic clock that starts when the
/// environment is created, and the buffer of marks and measures. The clock is the host's <see cref="Host.IClock"/>, so its resolution is
/// the host's; a test host with a manual clock gets exact values.
/// </summary>
/// <remarks>Threading: event-loop thread only. Resource, paint and event timing entries are not produced.</remarks>
public partial class Performance
{
    private static readonly string[] LegacyTimingNames =
    [
        "navigationStart", "unloadEventStart", "unloadEventEnd", "redirectStart", "redirectEnd", "fetchStart", "domainLookupStart",
        "domainLookupEnd", "connectStart", "connectEnd", "secureConnectionStart", "requestStart", "responseStart", "responseEnd",
        "domLoading", "domInteractive", "domContentLoadedEventStart", "domContentLoadedEventEnd", "domComplete", "loadEventStart", "loadEventEnd",
    ];

    private readonly ScriptingContext? _context;
    private readonly double _originEpoch;
    private readonly List<PerformanceEntry> _buffer = [];
    private readonly List<PerformanceObserver> _observers = [];
    private bool _observerTaskQueued;

    internal Performance(ScriptingContext context)
        : this()
    {
        _context = context;
        // Read the environment's origin, not the clock: Performance is created on first use, long after the environment.
        _originEpoch = context.Environment.TimeOriginEpoch;
        // The one navigation entry (Navigation Timing §4) comes first in the buffer: it starts at the time origin.
        _buffer.Add(PerformanceNavigationTiming.Make(context));
    }

    private ScriptingContext Env => _context ?? throw new InvalidOperationException("This Performance has no document.");

    /// <summary><c>performance.timeOrigin</c> (High Resolution Time §5.1): the time origin as milliseconds since the Unix epoch.</summary>
    public virtual partial double TimeOrigin => _originEpoch;

    /// <summary><c>performance.now()</c> (High Resolution Time §5.2): milliseconds since <see cref="TimeOrigin"/>, never decreasing.</summary>
    public virtual partial double Now() => Env.Environment.HighResNow();

    /// <summary><c>performance.toJSON()</c>: an object with <c>timeOrigin</c>.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object?> { ["timeOrigin"] = TimeOrigin };

    /// <summary><c>getEntries()</c> (Performance Timeline §4.2): every buffered entry, ordered by start time.</summary>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntries() => Filter(null, null);

    /// <summary><c>getEntriesByType(type)</c>: the buffered entries of one entry type.</summary>
    /// <param name="type">An entry type such as <c>mark</c> or <c>measure</c>.</param>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntriesByType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Filter(null, type);
    }

    /// <summary><c>getEntriesByName(name, type)</c>: the buffered entries with a name, optionally of one type.</summary>
    /// <param name="name">The entry name.</param>
    /// <param name="type">An entry type, or null for any.</param>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntriesByName(string name, string? type)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Filter(name, type);
    }

    private List<PerformanceEntry> Filter(string? name, string? type) => FilterEntries(_buffer, name, type);

    internal static List<PerformanceEntry> FilterEntries(List<PerformanceEntry> source, string? name, string? type)
    {
        var result = new List<PerformanceEntry>();
        foreach (PerformanceEntry e in source)
        {
            if ((name is null || e.Name == name) && (type is null || e.EntryType == type))
            {
                result.Add(e);
            }
        }

        // Stable by start time (Performance Timeline §4.2 "filter buffer by name and type" returns the list sorted by startTime).
        var indexed = new List<(PerformanceEntry Entry, int Index)>(result.Count);
        for (int i = 0; i < result.Count; i++)
        {
            indexed.Add((result[i], i));
        }

        indexed.Sort((a, b) => a.Entry.StartTime != b.Entry.StartTime ? a.Entry.StartTime.CompareTo(b.Entry.StartTime) : a.Index.CompareTo(b.Index));
        return indexed.ConvertAll(x => x.Entry);
    }

    /// <summary><c>mark(name, options)</c> (User Timing §2.1.1): records a named timestamp.</summary>
    /// <param name="markName">The mark's name; must not be a legacy <c>PerformanceTiming</c> attribute name.</param>
    /// <param name="markOptions"><c>startTime</c> (default <see cref="Now"/>, must not be negative) and <c>detail</c> (structured-cloned).</param>
    /// <exception cref="DomException"><c>SyntaxError</c> for a reserved name; <c>DataCloneError</c> when the detail cannot be cloned.</exception>
    /// <exception cref="ArgumentException">A negative <c>startTime</c> (a <c>TypeError</c> in script).</exception>
    public virtual partial PerformanceMark Mark(string markName, PerformanceMarkOptions? markOptions)
    {
        return CreateMark(markName, markOptions);
    }

    internal PerformanceMark CreateMark(string name, PerformanceMarkOptions? options)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (Array.IndexOf(LegacyTimingNames, name) >= 0)
        {
            throw WebErrors.Dom("Failed to construct 'PerformanceMark': '" + name + "' is part of the PerformanceTiming interface, and cannot be used as a mark name.", "SyntaxError");
        }

        double start = options?.StartTime ?? Now();
        if (start < 0)
        {
            throw WebErrors.TypeError("Failed to construct 'PerformanceMark': '" + start.ToString(System.Globalization.CultureInfo.InvariantCulture) + "' is not a valid startTime.");
        }

        object? detail = CloneDetail(options?.Detail);
        var mark = PerformanceMark.Make(name, start, detail);
        QueueEntry(mark);
        _buffer.Add(mark);
        return mark;
    }

    private object? CloneDetail(object? detail) =>
        detail is null ? null : StructuredClone.Clone(detail, null, Env.Messaging.CloneHost(null));

    /// <summary><c>clearMarks(name)</c> (User Timing §2.1.2): removes marks from the buffer.</summary>
    /// <param name="markName">Only marks with this name, or all marks when null.</param>
    public virtual partial void ClearMarks(string? markName) => _buffer.RemoveAll(e => e is PerformanceMark && (markName is null || e.Name == markName));

    /// <summary><c>measure(name, startOrOptions, endMark)</c> (User Timing §2.1.3): records the time between two points.</summary>
    /// <param name="measureName">The measure's name.</param>
    /// <param name="startOrMeasureOptions">A mark name or time for the start, or a <see cref="PerformanceMeasureOptions"/>.</param>
    /// <param name="endMark">A mark name for the end; not allowed together with an options object.</param>
    /// <exception cref="DomException"><c>SyntaxError</c> for a mark name no mark has.</exception>
    /// <exception cref="ArgumentException">Contradictory options or a negative time (a <c>TypeError</c> in script).</exception>
    public virtual partial PerformanceMeasure Measure(string measureName, Union<string, PerformanceMeasureOptions>? startOrMeasureOptions, string? endMark)
    {
        ArgumentNullException.ThrowIfNull(measureName);
        PerformanceMeasureOptions? options = startOrMeasureOptions is { } u && u.Is2 ? u.As2() : null;
        string? startName = startOrMeasureOptions is { } s && s.Is1 ? s.As1() : null;
        bool hasStart = options?.Start is not null, hasEnd = options?.End is not null, hasDuration = options?.Duration is not null;
        if (options is not null && (hasStart || hasEnd || hasDuration || options.Detail is not null))
        {
            if (endMark is not null)
            {
                throw WebErrors.TypeError("Failed to execute 'measure' on 'Performance': The measure options object must not be combined with an end mark.");
            }

            if (!hasStart && !hasEnd)
            {
                throw WebErrors.TypeError("Failed to execute 'measure' on 'Performance': The measure options object must have a 'start' or an 'end' member.");
            }

            if (hasStart && hasEnd && hasDuration)
            {
                throw WebErrors.TypeError("Failed to execute 'measure' on 'Performance': The measure options object must not have 'start', 'end' and 'duration' together.");
            }
        }

        double end;
        if (endMark is not null)
        {
            end = MarkToTimestamp(new Union<string, double>(endMark));
        }
        else if (hasEnd)
        {
            end = MarkToTimestamp(options!.End!.Value);
        }
        else if (hasStart && hasDuration)
        {
            end = MarkToTimestamp(options!.Start!.Value) + options.Duration!.Value;
        }
        else
        {
            end = Now();
        }

        double start;
        if (hasStart)
        {
            start = MarkToTimestamp(options!.Start!.Value);
        }
        else if (hasDuration && hasEnd)
        {
            start = MarkToTimestamp(options!.End!.Value) - options.Duration!.Value;
        }
        else if (startName is not null)
        {
            start = MarkToTimestamp(new Union<string, double>(startName));
        }
        else
        {
            start = 0;
        }

        object? detail = options?.Detail is null ? null : CloneDetail(options.Detail);
        var measure = PerformanceMeasure.Make(measureName, start, end - start, detail);
        QueueEntry(measure);
        _buffer.Add(measure);
        return measure;
    }

    /// <summary>"Convert a mark to a timestamp" (User Timing §3.1).</summary>
    private double MarkToTimestamp(Union<string, double> mark)
    {
        if (mark.Is2)
        {
            double t = mark.As2();
            return t < 0 ? throw WebErrors.TypeError("Failed to execute 'measure' on 'Performance': '" + t.ToString(System.Globalization.CultureInfo.InvariantCulture) + "' is not a valid time.") : t;
        }

        string name = mark.As1();
        if (Array.IndexOf(LegacyTimingNames, name) >= 0)
        {
            // §3.2: only navigationStart is known (it is the time origin); the other names need navigation timing.
            return name == "navigationStart" ? 0 : throw WebErrors.Dom("Failed to execute 'measure' on 'Performance': '" + name + "' is empty.", "InvalidAccessError");
        }

        for (int i = _buffer.Count - 1; i >= 0; i--)
        {
            if (_buffer[i] is PerformanceMark m && m.Name == name)
            {
                return m.StartTime;
            }
        }

        throw WebErrors.Dom("Failed to execute 'measure' on 'Performance': The mark '" + name + "' does not exist.", "SyntaxError");
    }

    /// <summary><c>clearMeasures(name)</c> (User Timing §2.1.4): removes measures from the buffer.</summary>
    /// <param name="measureName">Only measures with this name, or all measures when null.</param>
    public virtual partial void ClearMeasures(string? measureName) => _buffer.RemoveAll(e => e is PerformanceMeasure && (measureName is null || e.Name == measureName));

    // ---- observers (Performance Timeline §5) ------------------------------------------------------------------------------

    internal void Register(PerformanceObserver observer)
    {
        if (!_observers.Contains(observer))
        {
            _observers.Add(observer);
        }
    }

    internal void Unregister(PerformanceObserver observer) => _observers.Remove(observer);

    /// <summary>The buffered entries of a type, for an observer that asked for <c>buffered</c> entries.</summary>
    internal List<PerformanceEntry> BufferedOfType(string type) => FilterEntries(_buffer, null, type);

    /// <summary>"Queue a PerformanceEntry" (§5.1): hand the entry to every observer that watches its type and make sure the notify task is queued.</summary>
    private void QueueEntry(PerformanceEntry entry)
    {
        foreach (PerformanceObserver o in _observers)
        {
            o.Offer(entry);
        }

        QueueObserverTask();
    }

    internal void QueueObserverTask()
    {
        if (_observerTaskQueued)
        {
            return;
        }

        _observerTaskQueued = true;
        // "Queue a global task on the performance timeline task source": ordinary tasks of the loop here.
        Env.Loop.QueueTask(TaskSource.Miscellaneous, NotifyObservers);
    }

    private void NotifyObservers()
    {
        _observerTaskQueued = false;
        foreach (PerformanceObserver o in _observers.ToArray())
        {
            o.Notify(Env.Loop);
        }
    }
}

/// <summary><c>PerformanceEntry</c> (Performance Timeline §3): one timeline item.</summary>
public partial class PerformanceEntry
{
    private string _name = "";
    private double _start;
    private double _duration;

    internal void Init(string name, double start, double duration)
    {
        _name = name;
        _start = start;
        _duration = duration;
    }

    /// <summary>The entry's name.</summary>
    public virtual partial string Name => _name;

    /// <summary>The entry's type: <c>mark</c> or <c>measure</c>.</summary>
    public virtual partial string EntryType => "";

    /// <summary>When the entry starts, in milliseconds since the time origin.</summary>
    public virtual partial double StartTime => _start;

    /// <summary>The entry's duration in milliseconds; negative only for a measure whose end precedes its start.</summary>
    public virtual partial double Duration => _duration;

    /// <summary>The navigation the entry belongs to; always 0, as there is one document lifetime.</summary>
    public virtual partial ulong NavigationId => 0;

    /// <summary><c>toJSON()</c>: the entry's attributes as an object.</summary>
    public virtual partial object ToJSON() => new Dictionary<string, object?>
    {
        ["name"] = Name,
        ["entryType"] = EntryType,
        ["startTime"] = StartTime,
        ["duration"] = Duration,
    };
}

/// <summary><c>PerformanceMark</c> (User Timing §2.2): a named point in time.</summary>
public partial class PerformanceMark
{
    private object? _detail;

    internal static PerformanceMark Make(string name, double start, object? detail)
    {
        var mark = new PerformanceMark { _detail = detail };
        mark.Init(name, start, 0);
        return mark;
    }

    private partial void Construct(string markName, PerformanceMarkOptions? markOptions)
    {
        ScriptingContext context = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread; create the mark inside a task of the environment's loop or call ScriptingContext.MakeCurrent().");
        PerformanceMark made = context.GlobalPerformance.CreateMark(markName, markOptions);
        Init(made.Name, made.StartTime, 0);
        _detail = made._detail;
    }

    /// <summary>The entry type, <c>mark</c>.</summary>
    public override string EntryType => "mark";

    /// <summary>The structured clone of the <c>detail</c> given when the mark was made; null when there was none.</summary>
    public virtual partial object? Detail => _detail;
}

/// <summary><c>PerformanceMeasure</c> (User Timing §2.3): the time between two points.</summary>
public partial class PerformanceMeasure
{
    private object? _detail;

    internal static PerformanceMeasure Make(string name, double start, double duration, object? detail)
    {
        var measure = new PerformanceMeasure { _detail = detail };
        measure.Init(name, start, duration);
        return measure;
    }

    /// <summary>The entry type, <c>measure</c>.</summary>
    public override string EntryType => "measure";

    /// <summary>The structured clone of the <c>detail</c> given to <c>measure()</c>; null when there was none.</summary>
    public virtual partial object? Detail => _detail;
}
