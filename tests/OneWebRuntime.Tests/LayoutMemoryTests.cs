using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class LayoutMemoryTests
{
    [Fact]
    public void ASecondDocumentDoesNotReadTheFontsAgain()
    {
        _ = new LayoutEnv("<p>one</p>", 200, 100).Document.DocumentElement!.GetBoundingClientRect();
        var second = new LayoutEnv("<p>two</p>", 200, 100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = second.Document.DocumentElement!.GetBoundingClientRect();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 3 << 20, $"{allocated >> 10} KB");
    }
}
