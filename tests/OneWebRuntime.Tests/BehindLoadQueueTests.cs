using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class BehindLoadQueueTests
{
    private sealed class Never : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }

    // An answer that waits for the load of its document stays behind the tasks of a slow load, however long they take.
    [Fact]
    public void A_task_behind_the_load_is_not_let_through_by_elapsed_time()
    {
        var loop = new HtmlEventLoop(new Never());
        var ran = new List<string>();
        loop.QueueBehindLoadTask(() => ran.Add("answer"));
        Thread.Sleep(400);
        loop.QueueTask(TaskSource.DomManipulation, () => ran.Add("load"));
        while (loop.RunNextTask())
        {
        }

        Assert.Equal(["load", "answer"], ran);
    }
}
