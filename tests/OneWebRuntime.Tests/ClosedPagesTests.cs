using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class ClosedPagesTests
{
    // A platform object refers to its script object and through it to its engine, so anything the runtime carries from one window to the next
    // would keep a closed page. Twenty windows of one host, each with events, a frame and a page kept for going back to.
    [Fact]
    public void Windows_opened_and_closed_one_after_another_leave_nothing()
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var resolver = new TestResolver();
        resolver.Add("https://app.test/a", "<iframe src=/f></iframe><p>a</p>", "text/html", 200);
        resolver.Add("https://app.test/f", "<b>f</b>", "text/html", 200);
        resolver.Add("https://app.test/b", "<p>b</p>", "text/html", 200);
        var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Resolver = resolver, KeepDocument = _ => true };
        var engines = new List<WeakReference>();
        for (int i = 0; i < 20; i++)
        {
            UseAndClose(host, sync, engines);
        }

        for (int i = 0; i < 20 && engines.Exists(e => e.IsAlive); i++)
        {
            sync.RunUntilEmpty();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(20);
        }

        Assert.Empty(engines.FindAll(e => e.IsAlive));
        GC.KeepAlive(host);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UseAndClose(WebHost host, ManualSynchronizationContext sync, List<WeakReference> engines)
    {
        var window = Navigable.Create(host);
        Go("a");
        window.ActiveContext.RunClassicScript(
            "const t = new EventTarget(); t.addEventListener('x', e => { window.last = e }); t.dispatchEvent(new Event('x')); "
            + "window.kept = [new DOMRect(), document.body.classList, frames[0].document.body, new AbortController().signal]; "
            + "document.body.onclick = () => window; document.body.click()",
            "t.js");
        sync.RunUntilEmpty();
        engines.Add(new WeakReference(window.ActiveContext.Engine));
        Go("b");
        Assert.NotEmpty(window.KeptDocuments);
        engines.Add(new WeakReference(window.ActiveContext.Engine));
        window.Close();
        sync.RunUntilEmpty();

        void Go(string path)
        {
            Task<NavigationResult> navigation = window.NavigateAsync(new Uri("https://app.test/" + path));
            var waited = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                sync.RunUntilEmpty();
                Thread.Sleep(1);
            }
            while (!navigation.IsCompleted && waited.Elapsed < TimeSpan.FromSeconds(20));
            Assert.True(navigation.IsCompleted);
        }
    }
}
