using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Runs the scenarios of <c>testdata/oracle/window-order/index.html</c> (history, fragment navigation, message channels, window and
/// broadcast messages) against our engine through the C# API and compares the log with the one Chrome for Testing 156.0.8078.47 produced.
/// Two orderings are not compared because Chrome itself varies or differs by design: where a timer set with delay 0 falls relative to
/// message tasks (Chrome: both orders seen over runs; ours: after, as the timer needs the clock to move), and whether a timer set right
/// after <c>history.back()</c> runs before the traversal (Chrome: yes, the traversal waits for its browser process; ours: the traversal task
/// is queued first).
/// </summary>
public sealed class OracleOrderTests
{
    private static string Json(object? value) => value switch
    {
        null => "null",
        double d => d.ToString(CultureInfo.InvariantCulture),
        string s => "\"" + s + "\"",
        Dictionary<string, object?> o => "{" + string.Join(",", o.Select(kv => "\"" + kv.Key + "\":" + Json(kv.Value))) + "}",
        _ => value.ToString()!,
    };

    private static Dictionary<string, object?> N(double n) => new() { ["n"] = n };

    [Fact]
    public void History_and_message_ordering_match_Chrome()
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var storage = new InMemoryStorageResolver();
        var context = new ScriptingContext(new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Storage = storage }, new Uri("https://app.test/index.html"));
        Window w = context.WindowObject;
        var log = new List<string>();
        void L(string s) => log.Add(s);
        void Task(Action steps) { context.Loop.QueueTask(TaskSource.Miscellaneous, steps); sync.RunUntilEmpty(); }
        void Tick() { clock.Advance(TimeSpan.FromMilliseconds(30)); sync.RunUntilEmpty(); }
        string Frag() => w.Location.Hash.Length == 0 ? "(none)" : w.Location.Hash;
        string Part(string url) => url.Contains('#', StringComparison.Ordinal) ? url[(url.IndexOf('#', StringComparison.Ordinal) + 1)..] : "undefined";

        w.PopState += e => L("popstate state=" + Json(((PopStateEvent)e).State) + " hash=" + Frag());
        w.HashChange += e => L("hashchange " + Part(((HashChangeEvent)e).OldURL) + " -> " + Part(((HashChangeEvent)e).NewURL));

        // history
        uint afterFirst = 0;
        Task(() =>
        {
            w.History.PushState(N(1), "", "#one");
            afterFirst = w.History.Length;
            w.History.PushState(N(2), "", "#two");
            L("h: length grew by " + (w.History.Length - afterFirst));
            L("h: pushed state=" + Json(w.History.State) + " hash=" + Frag());
            w.History.ReplaceState(N(3), "", "#two");
            L("h: replaced state=" + Json(w.History.State));
        });
        Tick();
        L("h: no events yet");
        Task(() =>
        {
            w.History.Back();
            w.QueueMicrotask(() => L("h: microtask after back"));
            w.SetTimeout(() => L("h: timeout0 after back"), 0);
            L("h: sync after back state=" + Json(w.History.State) + " hash=" + Frag());
        });
        Tick();
        Task(() =>
        {
            w.Location.Hash = "#three";
            w.QueueMicrotask(() => L("h: microtask after hash set"));
            L("h: sync after hash set hash=" + Frag() + " state=" + Json(w.History.State));
        });
        Tick();
        Task(() =>
        {
            w.Location.Hash = "#three";
            L("h: same hash set is a no-op");
        });
        Tick();
        Task(() =>
        {
            w.History.Go(-2);
            L("h: sync after go(-2) hash=" + Frag());
        });
        Tick();
        Task(() => w.History.Forward());
        Tick();
        Task(() => w.History.Go(10));
        L("h: go(10) leaves hash=" + Frag());
        Tick();
        Task(() =>
        {
            w.History.PushState(null, "", "#four");
            L("h: forward entries dropped, length " + (w.History.Length == afterFirst + 1 ? "as expected" : "unexpected: " + w.History.Length));
            try { w.History.PushState(null, "", "https://example.org/"); } catch (WebDomException e) { L("h: cross-origin pushState " + e.Name); }
            try { w.History.PushState((Action)(() => { }), "", null); } catch (WebDomException e) { L("h: uncloneable pushState " + e.Name); }
        });
        Tick();

        // messages
        MessageChannel ch = null!;
        MessageChannel held = null!, outer = null!, inner = null!;
        Action<Event> onWin = e => L("m: window " + ((MessageEvent)e).Data + " origin=" + (((MessageEvent)e).Origin == w.Location.Origin).ToString().ToLowerInvariant());
        Task(() =>
        {
            ch = new MessageChannel();
            ch.Port1.SetEventHandler("message", new Listener(e => L("m: channel " + ((MessageEvent)e).Data)));
            w.Message += onWin;
            w.SetTimeout(() => L("m: timeout0"), 0);
            ch.Port2.PostMessage("one");
            w.PostMessage("two", "*");
            ch.Port2.PostMessage("four");
            w.QueueMicrotask(() => L("m: promise"));
            w.QueueMicrotask(() => L("m: queueMicrotask"));
            L("m: sync end");
        });
        Tick();
        Task(() =>
        {
            held = new MessageChannel();
            held.Port2.Message += e => L("m: held " + ((MessageEvent)e).Data);
            held.Port1.PostMessage("a");
            held.Port1.PostMessage("b");
        });
        Tick();
        L("m: held before start");
        Task(() =>
        {
            held.Port2.Start();
            w.QueueMicrotask(() => L("m: microtask after start"));
            L("m: started");
        });
        Tick();
        MessagePort? moved = null;
        Task(() =>
        {
            outer = new MessageChannel();
            inner = new MessageChannel();
            outer.Port2.SetEventHandler("message", new Listener(e =>
            {
                var m = (MessageEvent)e;
                L("m: outer " + m.Data + " ports=" + m.Ports.Count);
                moved = m.Ports[0];
                moved.SetEventHandler("message", new Listener(e2 => L("m: moved " + ((MessageEvent)e2).Data)));
            }));
            outer.Port1.PostMessage("here", new object[] { inner.Port2 });
            inner.Port1.PostMessage("early");
        });
        Tick();
        Task(() => inner.Port1.PostMessage("late"));
        Tick();
        Task(() =>
        {
            try { outer.Port1.PostMessage(1, new object[] { inner.Port2 }); } catch (WebDomException e) { L("m: re-transfer " + e.Name); }
            try { outer.Port1.PostMessage(1, new object[] { outer.Port1 }); } catch (WebDomException e) { L("m: self transfer " + e.Name); }
            w.Message -= onWin;
            w.PostMessage("wrong-origin", "https://example.org");
        });
        Tick();
        BroadcastChannel? bc1 = null, bc2 = null;
        Task(() =>
        {
            bc1 = new BroadcastChannel("order");
            bc2 = new BroadcastChannel("order");
            bc1.Message += _ => L("m: broadcast reached its sender");
            bc2.Message += e => L("m: broadcast " + ((MessageEvent)e).Data);
            bc1.PostMessage("three");
        });
        Tick();
        L("m: wrong target origin delivered nothing");
        Task(() => { bc1!.Close(); bc2!.Close(); });

        string expectedFile = FindExpected();
        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(expectedFile));
        List<string> chrome = [.. doc.RootElement.EnumerateArray().Select(e => e.GetString()!)];

        // Chrome orders the broadcast delivery through its browser process, so it lands anywhere after the sender; ours is a DOM manipulation task.
        static List<string> Normalize(IEnumerable<string> lines) =>
            [.. lines.Where(l => l is not ("m: timeout0" or "h: timeout0 after back") && l != "m: broadcast three")];
        Assert.Equal(Normalize(chrome), Normalize(log));
        Assert.Contains("m: broadcast three", log);
        Assert.Contains("m: broadcast three", chrome);
        Assert.Equal(["m: sync end", "m: promise", "m: queueMicrotask"], log.SkipWhile(l => l != "m: sync end").Take(3));
        Assert.True(log.IndexOf("m: timeout0") > log.IndexOf("m: channel four"));
        Assert.True(log.IndexOf("h: timeout0 after back") > log.IndexOf("hashchange two -> one"));
    }

    private sealed class Listener(Action<Event> action) : EventListener
    {
        public void HandleEvent(Event @event) => action(@event);
    }

    private static string FindExpected([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(here)!, "..", "..", "testdata", "oracle", "window-order", "chrome.expected.json"));
}
