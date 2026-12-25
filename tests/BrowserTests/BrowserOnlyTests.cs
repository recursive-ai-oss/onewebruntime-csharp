using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using JsComponents.OwrCards;
using JsComponents.TabContainer;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.PlatformTests;
using RecursiveAI.OneWebRuntime.Proxies;
using RecursiveAI.OneWebRuntime.Timing;
using RecursiveAI.OneWebRuntime.TrustedTypes;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>What only makes sense in a page: the event loop, scripts and modules, custom elements from script, and the typed proxies over them.</summary>
internal static class BrowserOnlyTests
{
    public static IReadOnlyList<PlatformTest> All { get; } =
    [
        new("loop.microtask_before_timeout", false, MicrotaskBeforeTimeout),
        new("loop.task_continuations_interleave", false, ContinuationsInterleave),
        new("promise.fetch_to_task", false, FetchToTask),
        new("events.token_to_abort_signal", false, TokenToAbortSignal),
        new("scripts.classic_and_module", false, ClassicAndModule),
        new("scripts.import_map_added_later", false, ImportMapAddedLater),
        new("custom_elements.defined_from_script", false, DefinedFromScript),
        new("loop.promise_continuation_order", false, PromiseContinuationOrder),
        new("proxies.lit_counter_card", false, LitCounterCard),
        new("proxies.tab_container", false, TabContainer),
        new("oneapp.shell_drives_script_elements", false, ShellDrivesScriptElements),
        new("proxies.page_objects_round_trip_in_arrays_and_objects", false, PageObjectsRoundTrip),
        new("errors.dom_exception_has_the_spec_name", false, DomExceptionName),
        new("errors.type_and_range_errors_map_to_dotnet_exceptions", false, TypeAndRangeErrors),
        new("errors.dotnet_exception_keeps_its_stack_in_the_page", false, DotnetStackInPage),
        new("errors.stacks_stitch_across_await_both_ways", false, StacksAcrossAwait),
        new("platform.locks_tasks_and_trusted_types", false, LocksTasksAndTrustedTypes),
        new("timing.page_entries_reach_csharp", false, TimingEntries),
    ];

    private static Window Win => BrowserWeb.Window;

    private static async Task LocksTasksAndTrustedTypes(IPlatformFixture f)
    {
        object? held = await Win.Navigator.Locks.Request("owr-test", @lock => Task.FromResult<object?>(@lock?.Name));
        Check.Equal("owr-test", held as string, "a lock is held while the callback's task runs, and its result comes back");
        object? posted = await Win.Scheduler.PostTask(() => "ran", null);
        Check.Equal("ran", posted as string, "a posted task runs and its result comes back");
        var policy = Win.TrustedTypes.CreatePolicy("owr-test", new TrustedTypePolicyOptions { CreateHTML = (input, _) => input.ToUpperInvariant() });
        Check.Equal("<B>", policy.CreateHTML("<b>").ToString(), "a trusted type gives its string through ToString");
    }

    private static async Task TimingEntries(IPlatformFixture f)
    {
        var seen = new TaskCompletionSource<string>();
        var observer = new PerformanceObserver((list, _, _) =>
        {
            foreach (PerformanceEntry entry in list.GetEntries())
            {
                if (entry is PerformancePaintTiming && entry.Name == "first-contentful-paint")
                {
                    seen.TrySetResult(entry.EntryType);
                }
            }
        });
        observer.Observe(new PerformanceObserverInit { Type = "paint", Buffered = true });
        BrowserWeb.Document.Body!.AppendChild(BrowserWeb.Document.CreateTextNode("painted"));
        Check.Equal("paint", await seen.Task.WaitAsync(System.TimeSpan.FromSeconds(10)), "a paint entry is a PerformancePaintTiming");
        observer.Disconnect();

        var changed = new TaskCompletionSource<int>();
        var mutations = new MutationObserver((records, _) => changed.TrySetResult(records.Count));
        mutations.Observe(BrowserWeb.Document.Body!, new MutationObserverInit { ChildList = true });
        BrowserWeb.Document.Body!.AppendChild(BrowserWeb.Document.CreateTextNode("more"));
        Check.Equal(1, await changed.Task.WaitAsync(System.TimeSpan.FromSeconds(10)), "a callback gets the list the page passes");
        mutations.Disconnect();
    }

    private static async Task MicrotaskBeforeTimeout(IPlatformFixture f)
    {
        var order = new List<string>();
        var done = new TaskCompletionSource();
        Win.SetTimeout(new Function(_ => { order.Add("timeout"); done.SetResult(); return null; }), 0);
        Win.QueueMicrotask(() => order.Add("microtask"));
        order.Add("sync");
        await done.Task;
        Check.EqualList(["sync", "microtask", "timeout"], order, "HTML 8.1.7: the microtask checkpoint runs before the next task");
    }

    private static async Task ContinuationsInterleave(IPlatformFixture f)
    {
        bool microtaskRan = false;
        Win.QueueMicrotask(() => microtaskRan = true);
        await Task.Delay(5);
        Check.True(microtaskRan, "a C# continuation after a delay runs after the page's microtasks");
        var tcs = new TaskCompletionSource<string>();
        Win.SetTimeout(new Function(_ => { tcs.SetResult("from the page"); return null; }), 1);
        Check.Equal("from the page", await tcs.Task, "a task completed by a page timer resumes the C# caller");
    }

    private static Task TokenToAbortSignal(IPlatformFixture f)
    {
        using var source = new System.Threading.CancellationTokenSource();
        AbortSignal signal = source.Token.ToAbortSignal();
        Check.True(!signal.Aborted, "the signal is live before cancellation");
        source.Cancel();
        Check.True(signal.Aborted, "cancelling the token aborts the signal");
        return Task.CompletedTask;
    }

    private static async Task FetchToTask(IPlatformFixture f)
    {
        Response response = await Win.Fetch("data:text/plain;charset=utf-8,hello");
        Check.Equal(200, (int)response.Status, "fetch of a data: URL");
        Check.Equal("hello", await response.Text(), "Response.text() is a Task<string>");
    }

    private static async Task ClassicAndModule(IPlatformFixture f)
    {
        await BrowserWeb.RunScriptAsync("window.__owrClassic = 40 + 2;");
        JSObject window = BrowserWeb.ToJSObject(Win);
        Check.Equal(42, window.GetPropertyAsInt32("__owrClassic"), "a classic script ran");
        await BrowserWeb.RunScriptAsync("const m = await import('data:text/javascript,export const v = 7;'); window.__owrModule = m.v;", isModule: true);
        await BrowserWeb.SettleAsync();
        Check.Equal(7, window.GetPropertyAsInt32("__owrModule"), "a module script with dynamic import() ran");
    }

    private static async Task ImportMapAddedLater(IPlatformFixture f)
    {
        BrowserWeb.AddImportMap("{\"imports\":{\"owr-late\":\"data:text/javascript,export const w = 9;\"}}");
        JSObject ns = await BrowserWeb.ImportModuleAsync("owr-late");
        Check.Equal(9, ns.GetPropertyAsInt32("w"), "a bare specifier resolves through an import map added after startup");
    }

    private static async Task DefinedFromScript(IPlatformFixture f)
    {
        await BrowserWeb.RunScriptAsync("customElements.define('x-greet', class extends HTMLElement { connectedCallback() { this.textContent = 'hi ' + (this.getAttribute('name') ?? ''); } });");
        Document doc = f.Document;
        Element greet = doc.CreateElement("x-greet");
        greet.SetAttribute("name", "c#");
        doc.GetElementById("root")!.AppendChild(greet);
        Check.Equal("hi c#", greet.TextContent!, "the element's own class from script ran its connectedCallback");
        Check.True(greet is HTMLElement, "an element of a script-defined class is an HTMLElement in C#");
        Check.Same(greet, doc.QuerySelector("x-greet"), "the same C# object comes back from a query");
    }

    private static async Task PromiseContinuationOrder(IPlatformFixture f)
    {
        await BrowserWeb.RunScriptAsync("window.__owrReady = Promise.resolve(1);");
        var order = new List<string>();
        var timer = new TaskCompletionSource();
        Win.SetTimeout(new Function(_ => { order.Add("timer"); timer.SetResult(); return null; }), 0);
        Win.QueueMicrotask(() => order.Add("microtask"));
        double value = await RecursiveAI.OneWebRuntime.Proxies.JsBridge.Get<Task<double>>(Win, "__owrReady");
        order.Add("continuation:" + value);
        await timer.Task;
        // Spec-guaranteed (HTML 8.1.7): the microtask runs before the timer task. Where the C# continuation falls relative to the timer depends on how
        // the runtime resumes it, so the whole order goes into the failure message and only these two facts are asserted.
        Check.True(order.IndexOf("microtask") < order.IndexOf("timer"), "the microtask runs before the timer: " + string.Join(" | ", order));
        Check.Equal(1.0, value, "the awaited page promise's value");
    }

    private static async Task LitCounterCard(IPlatformFixture f)
    {
        Document doc = f.Document;
        await AppFixture.MountAsync(doc, "", "/app/counter-card.js");
        var card = (OwrCounterCard)doc.CreateElement(OwrCounterCard.Tag);
        card.Heading = "Hello";
        card.Count = 2;
        doc.GetElementById("root")!.AppendChild(card);
        await card.UpdateComplete;
        Check.Equal("2", card.ShadowRoot!.QuerySelector(".value")!.TextContent!, "the shadow DOM shows the count the proxy set");
        double current = -1;
        card.CountChange += (_, e) => current = e.Detail.Current;
        Check.Equal(3.0, card.Increment(), "a typed method call returns its result");
        Check.Equal(3.0, current, "a typed event carries its typed detail");
        await card.UpdateComplete;
        Check.Equal("3", card.ShadowRoot!.QuerySelector(".value")!.TextContent!, "the component re-rendered");
        Check.Same(card, doc.QuerySelector(OwrCounterCard.Tag), "the typed proxy is the platform element");
    }

    private static async Task TabContainer(IPlatformFixture f)
    {
        await BrowserWeb.ImportModuleAsync("@github/tab-container-element");
        Document doc = f.Document;
        doc.GetElementById("root")!.InnerHTML =
            "<tab-container id=\"tabs\"><div role=\"tablist\"><button type=\"button\" role=\"tab\">One</button><button type=\"button\" role=\"tab\">Two</button></div>" +
            "<div role=\"tabpanel\">First</div><div role=\"tabpanel\" hidden>Second</div></tab-container>";
        var tabs = (TabContainerElement)doc.GetElementById("tabs")!;
        int changes = 0;
        tabs.TabContainerChange += (_, _) => changes++;
        tabs.SelectTab(1);
        Check.Equal(1.0, tabs.SelectedTabIndex, "selectedTabIndex after selectTab(1)");
        Check.Equal(1, changes, "the typed change event fired once");
        // The component shows a panel by assigning it to its panel slot (it does not hide the others), so the slot assignment is what to read.
        var panels = doc.QuerySelectorAll("[role=tabpanel]");
        Check.True(((Element)panels[1]!).AssignedSlot is not null, "the selected panel is assigned to the panel slot");
        Check.True(((Element)panels[0]!).AssignedSlot is null, "the first panel is no longer slotted after selecting the second tab");
    }

    // The native sample's window component mounted through OneApp's browser host: its markup uses the Lit card and the tab container, C# reads and
    // drives them through the typed proxies the markup's ref gives, and their events reach the component's handlers.
    private static async Task ShellDrivesScriptElements(IPlatformFixture f)
    {
        Document doc = f.Document;
        await BrowserWeb.ImportModuleAsync("/app/main.js");
        doc.GetElementById("root")!.InnerHTML = "<owr-shell id=\"shell\"></owr-shell>";
        await BrowserWeb.SettleAsync();
        JsComponents.Shell shell = ShellHost.Last ?? throw new CheckFailedException("the shell element was not mounted");
        OwrCounterCard card = shell.Card.Proxy;
        await card.UpdateComplete;
        Check.Equal("Clicks", card.Heading, "the card's heading follows the component's state");
        double count = card.Increment();
        Check.Equal(2.0, count, "increment adds the step the markup set");
        await BrowserWeb.SettleAsync();
        Check.Equal("count: 2", shell.Status, "the component's handler saw the card's typed event");
        shell.Tabs.Proxy.SelectTab(1);
        await BrowserWeb.SettleAsync();
        Check.Equal("tab: 1", shell.Status, "the component's handler saw the tab container's typed event");
        Check.Equal("count-change 0->2 | tab-container-change 1 | tab-container-changed 1", string.Join(" | ", shell.Log), "the handlers' log");
    }

    // ---- errors across the boundary ----

    // WebIDL 3.14.3: a DOMException is identified by its name; the page's thrown one arrives as a DomException with that name and its legacy code.
    private static Task DomExceptionName(IPlatformFixture f)
    {
        Document doc = f.Document;
        Element a = doc.GetElementById("a")!;
        DomException e = ThrownBy<DomException>(() => a.AppendChild(a), "a node cannot be its own child");
        Check.Equal("HierarchyRequestError", e.Name, "DOM 4.2.3 pre-insert validity: HierarchyRequestError");
        Check.Equal((ushort)3, e.Code, "the legacy code of HierarchyRequestError");
        DomException missing = ThrownBy<DomException>(() => a.RemoveChild(doc.CreateElement("i")), "removing a node that is not a child");
        Check.Equal("NotFoundError", missing.Name, "DOM 4.2.3 remove: NotFoundError");
        return Task.CompletedTask;
    }

    // Web IDL 3.2 conversions throw TypeError and RangeError in the page; the engine's bindings throw them from ArgumentException and
    // ArgumentOutOfRangeException, so C# sees the same exception types on both backends.
    private static Task TypeAndRangeErrors(IPlatformFixture f)
    {
        ArgumentException type = ThrownBy<ArgumentException>(() => _ = new Url.URL("not a url"), "an invalid URL string");
        Check.True(type is not ArgumentOutOfRangeException, "a TypeError is an ArgumentException, not an out-of-range one");
        Check.True(type.Data.Contains("page.stack"), "the page's stack text travels with it");
        ThrownBy<ArgumentOutOfRangeException>(() => BrowserWeb.Evaluate("new Array(-1)"), "a negative array length is a RangeError");
        return Task.CompletedTask;
    }

    // An object the page hands to C# comes back to the page as the same object wherever C# puts it: as an argument, in a list, in a list of lists, in a
    // dictionary, or inside a managed array the page itself handed over (its elements are the page's objects too).
    private static Task PageObjectsRoundTrip(IPlatformFixture f)
    {
        BrowserWeb.Evaluate("window.__owrMake = () => ({ x: 1 }); window.__owrMakeList = () => [{ x: 2 }, [{ x: 3 }]];");
        BrowserWeb.Evaluate("window.__owrCheck = (one, list, nested, map, fromPage) => [one.x, list[0].x, nested[0][0].x, map.k.x, fromPage[0].x, fromPage[1][0].x, Object.getPrototypeOf(one) === Object.prototype].join();");
        RecursiveAI.OneEcma.JsValue made = JsBridge.Invoke<RecursiveAI.OneEcma.JsValue>(Win, "__owrMake", []);
        RecursiveAI.OneEcma.JsValue list = JsBridge.Invoke<RecursiveAI.OneEcma.JsValue>(Win, "__owrMakeList", []);
        string seen = JsBridge.Invoke<string>(Win, "__owrCheck",
        [
            made,
            new List<RecursiveAI.OneEcma.JsValue> { made },
            new List<List<RecursiveAI.OneEcma.JsValue>> { new() { made } },
            new Dictionary<string, RecursiveAI.OneEcma.JsValue> { ["k"] = made },
            list,
        ]);
        Check.Equal("1,1,1,1,2,3,true", seen, "page objects in arguments, lists, nested lists, dictionaries and arrays from the page");
        return Task.CompletedTask;
    }

    // A .NET exception thrown inside a callback the page called reaches the page as an Error whose message is the exception's text, stack frames included.
    private static Task DotnetStackInPage(IPlatformFixture f)
    {
        BrowserWeb.Evaluate("window.__owrCatch = (f) => { try { f(); return 'returned'; } catch (e) { return String(e.message); } }");
        string message = JsBridge.Invoke<string>(Win, "__owrCatch", [ProxyCallback.From(() => ThrowBoom())]);
        Check.True(message.Contains("System.InvalidOperationException: owr-boom", StringComparison.Ordinal), "the page sees the .NET exception type and message: " + message);
        Check.True(message.Contains("   at ", StringComparison.Ordinal) && message.Contains(nameof(ThrowBoom), StringComparison.Ordinal), "the page sees the .NET frames: " + message);
        return Task.CompletedTask;
    }

    private static void ThrowBoom() => throw new InvalidOperationException("owr-boom");

    // C# awaiting a page promise that rejects sees the mapped exception with the page's stack beside the .NET async frames; a page awaiting a C# task
    // that faults sees the .NET exception text in its rejection.
    private static async Task StacksAcrossAwait(IPlatformFixture f)
    {
        BrowserWeb.Evaluate("window.__owrReject = () => Promise.reject(new TypeError('owr-async-type'))");
        ArgumentException rejected = await ThrowsAsync<ArgumentException>(() => JsBridge.InvokeAsync(Win, "__owrReject", []), "a rejected page promise");
        Check.True(rejected.Message.Contains("owr-async-type", StringComparison.Ordinal), "the TypeError's message");
        Check.True(((string)rejected.Data["page.stack"]!).Contains("__owrReject", StringComparison.Ordinal), "the page's stack names the page function");
        Check.True(rejected.StackTrace!.Contains("InvokeAsync", StringComparison.Ordinal), "the .NET stack has the async frames of the call that was awaited: " + rejected.StackTrace);

        BrowserWeb.Evaluate("window.__owrCatchAsync = (f) => Promise.resolve().then(f).then(() => 'resolved', (e) => String(e.message))");
        string message = await JsBridge.InvokeAsync<string>(Win, "__owrCatchAsync", [ProxyCallback.From<Task<object?>>(FaultLater)]);
        Check.True(message.Contains("System.InvalidOperationException: owr-async-boom", StringComparison.Ordinal) && message.Contains("   at ", StringComparison.Ordinal), "the page's rejection carries the .NET exception text: " + message);
    }

    private static async Task<object?> FaultLater()
    {
        await Task.Yield();
        throw new InvalidOperationException("owr-async-boom");
    }

    private static T ThrownBy<T>(Action action, string what)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T e)
        {
            return e;
        }

        throw new CheckFailedException(what + ": nothing of type " + typeof(T).Name + " was thrown");
    }

    private static async Task<T> ThrowsAsync<T>(Func<Task> action, string what)
        where T : Exception
    {
        try
        {
            await action();
        }
        catch (T e)
        {
            return e;
        }

        throw new CheckFailedException(what + ": nothing of type " + typeof(T).Name + " was thrown");
    }
}
