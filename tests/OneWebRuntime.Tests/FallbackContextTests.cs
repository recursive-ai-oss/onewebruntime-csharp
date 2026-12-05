using System;
using System.Threading;
using RecursiveAI.OneWebRuntime.Files;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// A thread's fallback context is made once and outlives the call that made it; tasks queued later go to the synchronization context current then.
public sealed class FallbackContextTests
{
    private sealed class Pump : SynchronizationContext
    {
        public int Posted;

        public override void Post(SendOrPostCallback d, object? state)
        {
            Posted++;
            d(state);
        }
    }

    [Fact]
    public void A_fallback_context_made_under_a_finished_synchronization_context_posts_to_the_current_one()
    {
        // A fresh thread, so no fallback exists on it yet.
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
            var dead = new SynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(new DeadPump());
            _ = WebContext.Current; // the per-thread fallback remembers the first context it sees
            var live = new Pump();
            SynchronizationContext.SetSynchronizationContext(live);
            bool ran = false;
            WebContext.Current.QueueTask(Hosting.TaskSource.FileReading, () => ran = true);
            Assert.True(ran);
            Assert.Equal(1, live.Posted);
            GC.KeepAlive(dead);
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void A_scope_disposed_on_another_thread_leaves_that_thread_s_context_alone()
    {
        // An async method that entered a scope and resumed on another thread disposes it there; the context current on that thread is not the scope's to change.
        var ctx = WebContext.CreateManual();
        IDisposable? scope = null;
        var entered = new Thread(() => scope = WebContext.Enter(ctx));
        entered.Start();
        entered.Join();
        WebContext? seen = null;
        var other = new Thread(() =>
        {
            WebContext mine = WebContext.Current;
            scope!.Dispose();
            seen = WebContext.Entered;
            Assert.Same(mine, seen);
        });
        other.Start();
        other.Join();
        Assert.NotNull(seen);
    }

    private sealed class DeadPump : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // work that has ended: nothing runs it
        }
    }
}
