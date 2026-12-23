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

    // Script of another document can ask an unloaded one for its styles after it was released.
    [Fact]
    public void AReleasedDocumentAskedForStylesIsNotKeptByTheHost()
    {
        var seams = new Host.WebHost();
        WeakReference released = ReleaseAndAsk(seams);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(released.IsAlive);
        GC.KeepAlive(seams);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference ReleaseAndAsk(Host.WebHost seams)
    {
        var host = new Dom.DomHost(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<style>p{color:red}</style><p>p</p>"), seams);
        host.Release();
        _ = host.Styles.Features;
        return new WeakReference(host);
    }

    // The documents of createHTMLDocument and DOMParser are never released: they must not subscribe at all.
    [Fact]
    public void ADocumentWithoutABrowsingContextIsNotKeptByTheHost()
    {
        var seams = new Host.WebHost();
        var host = new Dom.DomHost(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<p>p</p>"), seams);
        WeakReference sibling = AskSibling(host);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(sibling.IsAlive);
        GC.KeepAlive(host);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference AskSibling(Dom.DomHost host)
    {
        Dom.DomHost sibling = host.CreateSibling(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<style>p{color:red}</style><p>p</p>"));
        _ = sibling.Styles.Features;
        return new WeakReference(sibling);
    }
}
