using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Timing;

/// <summary>
/// <c>PerformanceObserver</c> (Performance Timeline §5): gets the entries of the types it watches in batches, from a task queued after they
/// were recorded. Navigation entries are only given buffered.
/// </summary>
/// <remarks>Threading: event-loop thread only. The constructor needs an active script environment (see <see cref="ScriptingContext.Current"/>).</remarks>
public partial class PerformanceObserver
{
    private static readonly string[] Supported = ["largest-contentful-paint", "layout-shift", "longtask", "mark", "measure", "navigation", "paint", "resource"];

    // Without layout nothing is painted and nothing moves.
    private static readonly string[] SupportedUnrendered = ["longtask", "mark", "measure", "navigation", "resource"];

    private static string[] Types => ScriptingContext.Current is { HostAsGiven.Layout: null } ? SupportedUnrendered : Supported;

    private PerformanceObserverCallback _callback = null!;
    private ScriptingContext _context = null!;
    private readonly HashSet<string> _types = [];
    private readonly List<PerformanceEntry> _buffer = [];
    private string _mode = "";
    private ulong _dropped;

    private partial void Construct(PerformanceObserverCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
        _context = ScriptingContext.Current ?? throw new InvalidOperationException("No script environment is active on this thread; create the observer inside a task of the environment's loop or call ScriptingContext.MakeCurrent().");
    }

    /// <summary><c>PerformanceObserver.supportedEntryTypes</c>: <c>largest-contentful-paint</c>, <c>layout-shift</c>, <c>longtask</c>, <c>mark</c>, <c>measure</c>, <c>navigation</c>, <c>paint</c> and <c>resource</c>; the three of them that need something painted only when the host has layout.</summary>
    public static partial IReadOnlyList<string> SupportedEntryTypes => Types;

    /// <summary><c>observe(options)</c> (§5.2): watches <c>entryTypes</c> (several types) or one <c>type</c> (optionally with <c>buffered</c> entries).</summary>
    /// <param name="options">Exactly one of <c>EntryTypes</c> and <c>Type</c>.</param>
    /// <exception cref="ArgumentException">Neither or both of <c>entryTypes</c> and <c>type</c> (a <c>TypeError</c> in script).</exception>
    /// <exception cref="DomException"><c>InvalidModificationError</c> when the observer already watches in the other mode.</exception>
    public virtual partial void Observe(PerformanceObserverInit? options)
    {
        if (options is null || (options.EntryTypes is null && options.Type is null))
        {
            throw WebErrors.TypeError("Failed to execute 'observe' on 'PerformanceObserver': either an 'entryTypes' or a 'type' member must be given.");
        }

        if (options.EntryTypes is not null && (options.Type is not null || options.Buffered is not null || options.DurationThreshold is not null))
        {
            throw WebErrors.TypeError("Failed to execute 'observe' on 'PerformanceObserver': an 'entryTypes' member cannot be combined with 'type', 'buffered' or 'durationThreshold'.");
        }

        Timing.Performance performance = _context.GlobalPerformance;
        performance.DrainResources();
        if (options.EntryTypes is not null)
        {
            if (_mode == "single")
            {
                throw WebErrors.Dom("This PerformanceObserver already observes a single type.", "InvalidModificationError");
            }

            var valid = new HashSet<string>();
            foreach (string t in options.EntryTypes)
            {
                if (Array.IndexOf(Types, t) >= 0)
                {
                    valid.Add(t);
                }
            }

            if (valid.Count == 0)
            {
                return;
            }

            _mode = "multiple";
            _types.Clear();
            _types.UnionWith(valid);
            Watch(performance);
            return;
        }

        if (_mode == "multiple")
        {
            throw WebErrors.Dom("This PerformanceObserver already observes several types.", "InvalidModificationError");
        }

        string type = options.Type!;
        if (Array.IndexOf(Types, type) < 0)
        {
            return;
        }

        _mode = "single";
        // What is on screen already is looked at now, so that a buffered observer gets it.
        _context.Rendering.Watch(type);
        _context.Rendering.Rendered();
        if (options.Buffered == true)
        {
            foreach (PerformanceEntry e in performance.BufferedOfType(type))
            {
                if (!_buffer.Contains(e))
                {
                    _buffer.Add(e);
                }
            }

            if (_buffer.Count > 0)
            {
                performance.QueueObserverTask();
            }
        }

        _types.Add(type);
        Watch(performance);
    }

    private void Watch(Timing.Performance performance)
    {
        // What has ended already is not news to an observer that starts now.
        if (_types.Contains("resource"))
        {
            _context.ResourcesObserved = true;
        }

        foreach (string type in _types)
        {
            _context.Rendering.Watch(type);
        }

        performance.Register(this);
    }

    /// <summary><c>disconnect()</c>: stops observing and drops the pending records.</summary>
    public virtual partial void Disconnect()
    {
        _context.GlobalPerformance.Unregister(this);
        _types.Clear();
        _buffer.Clear();
        _mode = "";
    }

    /// <summary><c>takeRecords()</c>: the pending entries, now removed from the observer.</summary>
    public virtual partial IReadOnlyList<PerformanceEntry> TakeRecords()
    {
        PerformanceEntry[] taken = [.. _buffer];
        _buffer.Clear();
        return taken;
    }

    internal bool Offer(PerformanceEntry entry)
    {
        if (!_types.Contains(entry.EntryType))
        {
            return false;
        }

        _buffer.Add(entry);
        return true;
    }

    /// <summary>"Notify observers" (§5.3) for one observer: call the callback with the pending entries.</summary>
    internal void Notify(HtmlEventLoop loop)
    {
        if (_buffer.Count == 0)
        {
            return;
        }

        IReadOnlyList<PerformanceEntry> entries = TakeRecords();
        ulong dropped = _dropped;
        _dropped = 0;
        try
        {
            _callback(PerformanceObserverEntryList.Of(entries), this, new PerformanceObserverCallbackOptions { DroppedEntriesCount = dropped });
        }
        catch (Exception e)
        {
            loop.ReportException(ErrorReport.FromException(e));
        }
    }
}

/// <summary><c>PerformanceObserverEntryList</c> (§5.4): the entries one observer callback receives.</summary>
public partial class PerformanceObserverEntryList
{
    private List<PerformanceEntry> _entries = [];

    internal static PerformanceObserverEntryList Of(IReadOnlyList<PerformanceEntry> entries) =>
        new() { _entries = Performance.FilterEntries([.. entries], null, null) };

    /// <summary>All entries, ordered by start time.</summary>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntries() => [.. _entries];

    /// <summary>The entries of one type.</summary>
    /// <param name="type">An entry type.</param>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntriesByType(string type) => Performance.FilterEntries(_entries, null, type);

    /// <summary>The entries with a name, optionally of one type.</summary>
    /// <param name="name">The entry name.</param>
    /// <param name="type">An entry type, or null for any.</param>
    public virtual partial IReadOnlyList<PerformanceEntry> GetEntriesByName(string name, string? type) => Performance.FilterEntries(_entries, name, type);
}
