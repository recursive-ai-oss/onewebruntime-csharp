using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Reporting;

/// <summary>
/// <c>ReportingObserver</c> (Reporting): observes and disconnects. No deprecation, intervention or crash report is ever made, so the
/// callback is not called and there are no records.
/// </summary>
public partial class ReportingObserver
{
    // Held for the day a report is made; none is now.
    private ReportingObserverCallback? _callback;

    private partial void Construct(ReportingObserverCallback callback, ReportingObserverOptions? options)
    {
        ArgumentNullException.ThrowIfNull(callback);
        _callback = callback;
    }

    /// <summary><c>observe()</c>.</summary>
    public virtual partial void Observe()
    {
    }

    /// <summary><c>disconnect()</c>.</summary>
    public virtual partial void Disconnect()
    {
    }

    /// <summary><c>takeRecords()</c>: empty.</summary>
    public virtual partial IReadOnlyList<Report> TakeRecords() => [];
}
