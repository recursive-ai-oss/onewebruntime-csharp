using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using RecursiveAI.OneWebRuntime.Html;
using static RecursiveAI.OneWebRuntime.Tests.DomFixture;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class DomShadowTests
{
    private const string Page = "<!doctype html><html><body><div id=h><p slot=a id=pa>1</p><i id=pi>2</i></div></body></html>";

    private static ShadowRoot Attach(Element host, ShadowRootMode mode, string html, SlotAssignmentMode assignment = SlotAssignmentMode.Named)
    {
        var root = host.AttachShadow(new ShadowRootInit { Mode = mode, SlotAssignment = assignment });
        root.InnerHTML = html;
        return root;
    }

    [Fact]
    public void Open_roots_are_exposed_and_closed_roots_are_not()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var h = doc.Id("h");
        Assert.Null(h.ShadowRoot);
        var root = Attach(h, ShadowRootMode.Open, "<span id=in></span>");
        Assert.Same(root, h.ShadowRoot);
        Assert.Same(h, root.Host);
        Assert.Equal(ShadowRootMode.Open, root.Mode);
        Assert.Equal((ushort)11, root.NodeType);
        Assert.Null(root.ParentNode);
        Assert.Same(root, root.GetElementById("in")!.GetRootNode());
        Assert.Same(doc, root.GetElementById("in")!.GetRootNode(new GetRootNodeOptions { Composed = true }));

        var (_, doc2, _, _) = DomFixture.Make(Page);
        var h2 = doc2.Id("h");
        var closed = Attach(h2, ShadowRootMode.Closed, "<slot id=s></slot>");
        Assert.Null(h2.ShadowRoot);
        Assert.Same(closed, h2.ShadowRootInternal);
        // A slot in a closed root is not reported as assignedSlot to script.
        Assert.Null(doc2.Id("pi").AssignedSlot);
        Assert.Equal("NotSupportedError", new Action(() => h2.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open })).Name());
    }

    [Fact]
    public void Named_and_manual_slot_assignment()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var h = doc.Id("h");
        var root = Attach(h, ShadowRootMode.Open, "<slot name=a id=sa></slot><slot id=sd><u>fallback</u></slot>");
        var sa = (HTMLSlotElement)root.GetElementById("sa")!;
        var sd = (HTMLSlotElement)root.GetElementById("sd")!;
        Assert.Equal(["pa"], sa.AssignedNodes().Select(n => ((Element)n).Id));
        Assert.Equal(["pi"], sd.AssignedElements().Select(n => n.Id));
        Assert.Same(sa, doc.Id("pa").AssignedSlot);
        Assert.Same(sd, doc.Id("pi").AssignedSlot);
        Assert.Equal("2", Assert.Single(sd.AssignedNodes(new AssignedNodesOptions { Flatten = true })).TextContent);

        var (_, doc2, _, _) = DomFixture.Make(Page);
        var h2 = doc2.Id("h");
        var root2 = Attach(h2, ShadowRootMode.Open, "<slot id=m></slot>", SlotAssignmentMode.Manual);
        var m = (HTMLSlotElement)root2.GetElementById("m")!;
        Assert.Empty(m.AssignedNodes());
        m.Assign([new Union<Element, Text>(doc2.Id("pi"))]);
        Assert.Same(doc2.Id("pi"), Assert.Single(m.AssignedNodes()));
        Assert.Same(m, doc2.Id("pi").AssignedSlot);
    }

    [Fact]
    public void Events_retarget_across_open_roots_and_hide_closed_internals()
    {
        foreach (var mode in new[] { ShadowRootMode.Open, ShadowRootMode.Closed })
        {
            var (_, doc, _, _) = DomFixture.Make(Page);
            var h = doc.Id("h");
            var root = Attach(h, mode, "<div id=wrap><button id=b></button></div>");
            var b = root.GetElementById("b")!;
            EventTarget? targetAtBody = null, targetAtInner = null;
            IReadOnlyList<EventTarget>? pathAtBody = null, pathAtInner = null;
            doc.Body!.On("ping", e => { targetAtBody = e.Target; pathAtBody = e.ComposedPath(); });
            root.On("ping", e => { targetAtInner = e.Target; pathAtInner = e.ComposedPath(); });

            var ping = new Event("ping", new EventInit { Bubbles = true, Composed = true });
            Assert.True(b.DispatchEvent(ping));
            Assert.Same(h, targetAtBody);
            Assert.Same(b, targetAtInner);
            Assert.Contains(h, pathAtBody!);
            Assert.Contains(doc.Body, pathAtBody!);
            // Observed in DOM 2.9 terms: an open root's internals are visible from outside, a closed root's are hidden.
            Assert.Equal(mode == ShadowRootMode.Open, pathAtBody!.Contains(b));
            Assert.Equal(mode == ShadowRootMode.Open, pathAtBody!.Contains(root));
            Assert.Contains(b, pathAtInner!);
            Assert.Contains(root, pathAtInner!);
            // The composed path is empty outside dispatch (DOM 2.2).
            Assert.Empty(ping.ComposedPath());

            // A non-composed event stops at the root.
            bool reached = false;
            doc.Body!.On("quiet", _ => reached = true);
            b.DispatchEvent(new Event("quiet", new EventInit { Bubbles = true }));
            Assert.False(reached);
        }
    }

    [Fact]
    public void Slotchange_fires_at_the_slot_after_observers_are_notified()
    {
        var (host, doc, _, _) = DomFixture.Make(Page);
        var h = doc.Id("h");
        var root = Attach(h, ShadowRootMode.Open, "<slot id=sd></slot>");
        var sd = (HTMLSlotElement)root.GetElementById("sd")!;
        var seen = new List<string>();
        sd.On("slotchange", e => seen.Add(e.Type + ":" + ReferenceEquals(e.Target, sd) + ":" + e.Bubbles + ":" + e.Composed));
        host.Document.NotifyMutationObservers();
        seen.Clear();
        h.AppendChild(doc.CreateElement("b"));
        Assert.Empty(seen);
        host.Document.NotifyMutationObservers();
        Assert.Equal(["slotchange:True:True:False"], seen);
    }

    [Fact]
    public void Serialization_writes_roots_only_when_asked()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var h = doc.Id("h");
        var root = h.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open, Serializable = true });
        root.InnerHTML = "<slot></slot>";
        Assert.DoesNotContain("template", h.InnerHTML, StringComparison.Ordinal);
        Assert.StartsWith("<template shadowrootmode=\"open\" shadowrootserializable=\"\"><slot></slot></template>", h.GetHTML(new GetHTMLOptions { SerializableShadowRoots = true }), StringComparison.Ordinal);
        var other = doc.CreateElement("section");
        other.SetHTMLUnsafe("<div id=z><template shadowrootmode=open><b>x</b></template></div>");
        Assert.NotNull(other.FirstElementChild!.ShadowRoot);
    }

    [Fact]
    public void Selectors_can_run_inside_a_shadow_root()
    {
        var (_, doc, _, _) = DomFixture.Make(Page);
        var h = doc.Id("h");
        var root = Attach(h, ShadowRootMode.Open, "<div class=c><span class=c></span></div>");
        Assert.Equal(2u, root.QuerySelectorAll(".c").Length);
        Assert.Null(doc.QuerySelector(".c"));
    }
}
