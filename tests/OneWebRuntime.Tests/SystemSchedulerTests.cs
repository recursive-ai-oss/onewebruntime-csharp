using System;
using System.Threading;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class SystemSchedulerTests
{
    [Fact]
    public void A_frame_request_whose_handle_is_dropped_still_fires_after_a_collection()
    {
        var scheduler = new SystemScheduler(new ManualClock(DateTimeOffset.UnixEpoch));
        using var fired = new ManualResetEventSlim();
        // The handle is discarded, as the frame request of a document does: nothing else references the timer.
        _ = scheduler.RequestFrame(_ => fired.Set());
        _ = scheduler.Schedule(TimeSpan.FromMilliseconds(5), () => { });
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(fired.Wait(TimeSpan.FromSeconds(5)));
    }
}
