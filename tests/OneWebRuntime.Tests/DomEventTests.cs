using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class DomEventTests
{
    [Fact]
    public void Capture_target_and_bubble_run_in_order_with_phases()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var p = doc.Id("p1");
        var log = new List<string>();
        a.AddEventListener("go", e => log.Add("a-bubble:" + e.EventPhase));
        a.AddEventListener("go", e => log.Add("a-capture:" + e.EventPhase), new AddListenerOptions(Capture: true));
        p.AddEventListener("go", e => log.Add("p:" + e.EventPhase + ":" + ReferenceEquals(e.CurrentTarget, p)));
        Assert.True(p.DispatchEvent(new EventObject("go", bubbles: true)));
        Assert.Equal(["a-capture:1", "p:2:True", "a-bubble:3"], log);
        log.Clear();
        p.DispatchEvent(new EventObject("go"));
        Assert.Equal(["a-capture:1", "p:2:True"], log);
    }

    [Fact]
    public void Once_passive_duplicates_and_removal()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        int onceCalls = 0, dupCalls = 0;
        a.AddEventListener("x", _ => onceCalls++, new AddListenerOptions(Once: true));
        EventListenerCallback dup = _ => dupCalls++;
        a.AddEventListener("x", dup);
        a.AddEventListener("x", dup);
        bool? prevented = null;
        a.AddEventListener("x", e => { e.PreventDefault(); prevented = e.DefaultPrevented; }, new AddListenerOptions(Passive: true));
        var ev = new EventObject("x", cancelable: true);
        Assert.True(a.DispatchEvent(ev));
        Assert.False(prevented);
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(1, onceCalls);
        Assert.Equal(2, dupCalls);
        Assert.True(a.RemoveEventListener("x", dup));
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(2, dupCalls);

        var nonPassive = new EventObject("y", cancelable: true);
        a.AddEventListener("y", e => e.PreventDefault());
        Assert.False(a.DispatchEvent(nonPassive));
        Assert.True(nonPassive.DefaultPrevented);
    }

    [Fact]
    public void An_abort_signal_removes_a_listener_and_an_aborted_one_adds_nothing()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var controller = new AbortControllerObject(doc.Host);
        int calls = 0;
        a.AddEventListener("x", _ => calls++, new AddListenerOptions(Signal: controller.Signal));
        a.DispatchEvent(new EventObject("x"));
        controller.Abort();
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(1, calls);
        a.AddEventListener("x", _ => calls++, new AddListenerOptions(Signal: controller.Signal));
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Handlers_keep_their_position_and_stop_immediate_propagation_works()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var log = new List<string>();
        a.AddEventListener("x", _ => log.Add("A"));
        a.SetEventHandler("x", _ => log.Add("h1"));
        a.AddEventListener("x", _ => log.Add("B"));
        a.SetEventHandler("x", _ => log.Add("h2"));
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(["A", "h2", "B"], log);
        log.Clear();
        a.SetEventHandler("x", null);
        a.SetEventHandler("x", _ => log.Add("h3"));
        a.DispatchEvent(new EventObject("x"));
        Assert.Equal(["A", "B", "h3"], log);

        log.Clear();
        var p = doc.Id("p1");
        p.AddEventListener("s", e => { log.Add("1"); e.StopImmediatePropagation(); });
        p.AddEventListener("s", _ => log.Add("2"));
        a.AddEventListener("s", _ => log.Add("parent"));
        p.DispatchEvent(new EventObject("s", bubbles: true));
        Assert.Equal(["1"], log);
        log.Clear();
        var q = doc.Id("p2");
        q.AddEventListener("s", e => e.StopPropagation());
        q.AddEventListener("s", _ => log.Add("same"));
        q.DispatchEvent(new EventObject("s", bubbles: true));
        Assert.Equal(["same"], log);
    }

    [Fact]
    public void Redispatching_a_dispatching_event_is_an_invalid_state_error_and_listener_errors_reach_the_console()
    {
        var (_, doc, _, console) = DomFixture.Make();
        var a = doc.Id("a");
        string? inner = null;
        var ev = new EventObject("x");
        a.AddEventListener("x", e => inner = new Action(() => a.DispatchEvent(e)).Name());
        a.AddEventListener("x", _ => throw new InvalidOperationException("boom"));
        int after = 0;
        a.AddEventListener("x", _ => after++);
        a.DispatchEvent(ev);
        Assert.Equal("InvalidStateError", inner);
        Assert.Equal(1, after);
        var message = Assert.Single(console.Messages);
        Assert.Equal(ConsoleLevel.Error, message.Level);
        Assert.Contains("boom", message.Text, StringComparison.Ordinal);
        Assert.False(ev.IsTrusted);
        Assert.True(a.DispatchEvent(ev));
    }

    [Fact]
    public void Custom_events_carry_detail_and_non_node_targets_work()
    {
        var target = new EventTargetObject();
        object? seen = null;
        target.AddEventListener("c", e => seen = ((CustomEventObject)e).Detail);
        target.DispatchEvent(new CustomEventObject("c", detail: "payload"));
        Assert.Equal("payload", seen);
    }

    [Fact]
    public void Abort_signals_abort_timeout_and_any()
    {
        var (host, _, clock, _) = DomFixture.Make();
        var c = new AbortControllerObject(host);
        var order = new List<string>();
        c.Signal.SetOnAbort(_ => order.Add("event"));
        c.Signal.AddAlgorithm(() => order.Add("algorithm"));
        Assert.False(c.Signal.Aborted);
        c.Signal.ThrowIfAborted();
        var token = c.Signal.Token;
        Assert.False(token.IsCancellationRequested);
        c.Abort("why");
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(["algorithm", "event"], order);
        Assert.Equal("why", c.Signal.Reason);
        Assert.Equal("why", Assert.Throws<AbortReasonException>(c.Signal.ThrowIfAborted).Reason);
        c.Abort("again");
        Assert.Equal("why", c.Signal.Reason);

        var d = new AbortControllerObject(host);
        d.Abort();
        Assert.Equal("AbortError", ((WebDomException)d.Signal.Reason!).Name);
        Assert.Equal(20, ((WebDomException)d.Signal.Reason!).Code);

        var timeout = AbortSignalObject.Timeout(host.Seams, 500, host);
        var timeoutEvents = 0;
        timeout.SetOnAbort(_ => timeoutEvents++);
        clock.Advance(TimeSpan.FromMilliseconds(499));
        Assert.False(timeout.Aborted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(timeout.Aborted);
        Assert.Equal("TimeoutError", ((WebDomException)timeout.Reason!).Name);
        Assert.Equal(1, timeoutEvents);

        var e1 = new AbortControllerObject(host);
        var e2 = new AbortControllerObject(host);
        var any = AbortSignalObject.Any([e1.Signal, e2.Signal], host);
        var chained = AbortSignalObject.Any([any], host);
        var anyOrder = new List<string>();
        any.SetOnAbort(_ => anyOrder.Add("any"));
        chained.SetOnAbort(_ => anyOrder.Add("chained"));
        e2.Abort("two");
        Assert.True(any.Aborted);
        Assert.Equal("two", any.Reason);
        Assert.Equal("two", chained.Reason);
        Assert.Equal(["any", "chained"], anyOrder);
        Assert.False(e1.Signal.Aborted);
        Assert.True(AbortSignalObject.Any([c.Signal], host).Aborted);
        Assert.True(AbortSignalObject.AbortedSignal().Aborted);
    }
}

public sealed class DomLifetimeTests
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Churn(DomHost host, NodeObject doc, int trees)
    {
        var body = doc.Body!;
        for (int i = 0; i < trees; i++)
        {
            var d = doc.CreateElement("div");
            d.AppendChild(doc.CreateElement("span")).AppendChild(doc.CreateTextNode("t"));
            body.AppendChild(d);
            d.Remove();
        }
        // Parser-made nodes never get objects; removing them must still free their slots.
        body.InnerHtml = string.Concat(System.Linq.Enumerable.Repeat("<div><b>x</b></div>", trees));
        body.InnerHtml = string.Empty;
    }

    [Fact]
    public void Detached_trees_nobody_references_are_collected_and_released()
    {
        var (host, doc, _, _) = DomFixture.Make();
        doc.Body!.InnerHtml = string.Empty;
        GC.Collect();
        host.Sweep();
        host.Document.Commit();
        int baseline = host.Document.NodeCount;
        Churn(host, doc, 500);
        Assert.True(host.Document.NodeCount > baseline + 1000);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        int released = host.Sweep();
        host.Document.Commit();
        Assert.True(released >= 500, "released " + released);
        Assert.Equal(baseline, host.Document.NodeCount);
        Assert.Equal(0, host.Sweep());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (NodeObject Child, WeakReference Parent) DetachedPair(DomHost host, NodeObject doc)
    {
        var parent = doc.CreateElement("div");
        var child = doc.CreateElement("span");
        parent.AppendChild(child);
        var weak = new WeakReference(parent);
        return (child, weak);
    }

    [Fact]
    public void A_detached_tree_is_held_as_a_unit_by_any_object_in_it()
    {
        var (host, doc, _, _) = DomFixture.Make();
        var (child, parentRef) = DetachedPair(host, doc);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.True(parentRef.IsAlive);
        Assert.Same(parentRef.Target, child.ParentNode);
        Assert.Equal(0, host.Sweep());
        Assert.False(child.Node.IsStale);
        // Inserting the child elsewhere frees the old parent.
        doc.Body!.AppendChild(child);
        Assert.True(child.IsConnected);
        Assert.Null(child.KeptParent);
        GC.KeepAlive(child);
    }

    [Fact]
    public void Connected_nodes_keep_their_object_identity_without_references()
    {
        var (host, doc, _, _) = DomFixture.Make();
        var id = WeakFirst(doc);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.True(id.IsAlive);
        Assert.Same(id.Target, doc.Id("a"));
        GC.KeepAlive(host);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WeakFirst(NodeObject doc) => new(doc.Id("a"));
}
