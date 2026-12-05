using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.PlatformTests;

/// <summary>DOM Standard event dispatch as C# sees it: listeners as delegates, phases, options, abort signals.</summary>
public static class EventTests
{
    /// <summary>The tests of this area.</summary>
    public static IEnumerable<PlatformTest> All { get; } =
    [
        new("events.capture_target_bubble", true, CaptureTargetBubble),
        new("events.once_duplicates_removal", true, OnceDuplicatesRemoval),
        new("events.prevent_default", true, PreventDefault),
        new("events.abort_signal", true, AbortSignalRemovesAndConverts),
        new("events.csharp_event_on_element", true, CSharpEvent),
        new("events.custom_event_detail", true, CustomEventDetail),
    ];

    public sealed class Listener(Action<Event> handler) : EventListener
    {
        public void HandleEvent(Event @event) => handler(@event);
    }

    private static Listener L(Action<Event> handler) => new Listener(handler);

    private static Task CaptureTargetBubble(IPlatformFixture f)
    {
        Document doc = f.Document;
        Element a = doc.GetElementById("a")!;
        Element p = doc.GetElementById("p1")!;
        var log = new List<string>();
        a.AddEventListener("go", L(e => log.Add("a-bubble:" + e.EventPhase)), default(Union<AddEventListenerOptions, bool>?));
        a.AddEventListener("go", L(e => log.Add("a-capture:" + e.EventPhase)), new Union<AddEventListenerOptions, bool>(true));
        p.AddEventListener("go", L(e => log.Add("p:" + e.EventPhase + ":" + ReferenceEquals(e.CurrentTarget, p))));
        Check.True(p.DispatchEvent(new Event("go", new EventInit { Bubbles = true })), "dispatchEvent of a non-cancelable event returns true");
        Check.EqualList(["a-capture:1", "p:2:True", "a-bubble:3"], log, "capture, target, bubble with phases and identity");
        log.Clear();
        p.DispatchEvent(new Event("go"));
        Check.EqualList(["a-capture:1", "p:2:True"], log, "a non-bubbling event skips the bubble phase");
        return Task.CompletedTask;
    }

    private static Task OnceDuplicatesRemoval(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        int once = 0, dup = 0;
        a.AddEventListener("x", L(_ => once++), new Union<AddEventListenerOptions, bool>(new AddEventListenerOptions { Once = true }));
        EventListener d = L(_ => dup++);
        a.AddEventListener("x", d);
        a.AddEventListener("x", d);
        a.DispatchEvent(new Event("x"));
        a.DispatchEvent(new Event("x"));
        Check.Equal(1, once, "a once listener runs once");
        Check.Equal(2, dup, "the same listener added twice is one registration");
        a.RemoveEventListener("x", d);
        a.DispatchEvent(new Event("x"));
        Check.Equal(2, dup, "a removed listener does not run");
        return Task.CompletedTask;
    }

    private static Task PreventDefault(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        a.AddEventListener("c", L(e => e.PreventDefault()));
        Check.True(!a.DispatchEvent(new Event("c", new EventInit { Cancelable = true })), "dispatchEvent returns false when a listener cancels");
        Check.True(a.DispatchEvent(new Event("c")), "a non-cancelable event cannot be canceled");
        return Task.CompletedTask;
    }

    private static Task AbortSignalRemovesAndConverts(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        var controller = new AbortController();
        int calls = 0;
        a.AddEventListener("s", L(_ => calls++), new Union<AddEventListenerOptions, bool>(new AddEventListenerOptions { Signal = controller.Signal }));
        CancellationToken token = controller.Signal.Token;
        a.DispatchEvent(new Event("s"));
        Check.Equal(1, calls, "the listener runs before the abort");
        Check.True(!token.IsCancellationRequested, "the token is live before the abort");
        controller.Abort();
        Check.True(token.IsCancellationRequested, "aborting the signal cancels the token");
        a.DispatchEvent(new Event("s"));
        Check.Equal(1, calls, "an aborted signal removed the listener");
        return Task.CompletedTask;
    }

    private static Task CSharpEvent(IPlatformFixture f)
    {
        var el = (HTMLElement)f.Document.GetElementById("a")!;
        int clicks = 0;
        Action<Event> handler = _ => clicks++;
        el.ClickEvent += handler;
        el.DispatchEvent(new Event("click"));
        Check.Equal(1, clicks, "a handler added with += runs");
        el.ClickEvent -= handler;
        el.DispatchEvent(new Event("click"));
        Check.Equal(1, clicks, "a handler removed with -= does not run");
        return Task.CompletedTask;
    }

    private static Task CustomEventDetail(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        string? seen = null;
        a.AddEventListener("hello", L(e => seen = ((CustomEvent)e).Detail as string));
        a.DispatchEvent(new CustomEvent("hello", new CustomEventInit { Detail = "world" }));
        Check.Equal("world", seen!, "a custom event carries its detail");
        return Task.CompletedTask;
    }
}
