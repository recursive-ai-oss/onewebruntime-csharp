using System;
using System.Runtime.CompilerServices;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A node's script object is kept on the node: one per node for the page's scripts, and collected with it.</summary>
public sealed class NodeWrapperTests
{
    private static void Collect()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    [Fact]
    public void A_node_keeps_one_wrapper_and_its_properties_across_collections()
    {
        var env = new Env(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<body></body>"));
        env.Script("const made = document.createElement('div'); made.append(document.createElement('b')); made.firstChild.mine = 1; "
            + "document.body.append(document.createElement('p')); document.body.firstChild.mine = 2");
        Collect();
        env.Script("log(made.firstChild.mine, made.firstChild.parentNode === made, document.body.firstChild.mine, "
            + "document.body.firstChild.parentNode === document.body, document.body.ownerDocument === document)");
        Assert.Equal(["1 true 2 true true"], env.Log);
        var body = env.Page.Realm.Wrap(env.Page.Dom!.DocumentObject.Body!).AsObject;
        Assert.Same(env.Page.Realm.Js.Evaluate("document.body").AsObject, body);
        Assert.True(WebRealm.TryUnwrap<Node>(env.Page.Realm.Js.Evaluate("made.firstChild.parentNode"), out var again));
        Assert.True(WebRealm.TryUnwrap<Node>(env.Page.Realm.Js.Evaluate("made"), out var first));
        Assert.Same(first, again);
    }

    [Fact]
    public void An_isolated_world_has_its_own_wrapper_of_the_same_node()
    {
        var env = new Env(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<body></body>"));
        env.Script("document.body.mine = 1");
        RecursiveAI.OneWebRuntime.Hosting.ScriptWorld world = env.Page.GetOrCreateIsolatedWorld("tool");
        var node = env.Page.Dom!.DocumentObject.Body!;
        JsValue theirs = world.Realm.Wrap(node);
        Assert.NotSame(env.Page.Realm.Wrap(node).AsObject, theirs.AsObject);
        Assert.Same(theirs.AsObject, world.Realm.Wrap(node).AsObject);
        env.Page.Loop.QueueTask(TaskSource.DomManipulation, () => Assert.Equal("undefined true", world.Realm.Js.ToDisplayString(world.Evaluate("document.body.mine + ' ' + (document.body.parentNode.lastChild === document.body)"))));
        env.Run();
        Assert.True(WebRealm.TryUnwrap<Node>(theirs, out var unwrapped));
        Assert.Same(node, unwrapped);
    }

    [Fact]
    public void A_node_keeps_its_wrapper_when_another_document_adopts_it()
    {
        Rig r = new Rig().Page("/a", "<p id=p>in the frame</p><script>window.peek = () => document.body.lastChild</script>").Start("<iframe src=/a></iframe>");
        r.Script("window.el = document.createElement('div'); el.mine = 1; const other = document.implementation.createHTMLDocument(); "
            + "other.body.append(el); window.a = other.body.lastChild === el; document.body.append(el); window.b = document.body.lastChild === el");
        Assert.Equal("true true", r.Eval("a + ' ' + b"));
        r.Script("frames[0].document.body.append(el)");
        Assert.Equal("true true 1", r.Eval("(frames[0].document.body.lastChild === el) + ' ' + (frames[0].peek() === el) + ' ' + frames[0].peek().mine"));
        // The other way round, and then without the frame the node came from.
        r.Script("window.p = frames[0].document.getElementById('p'); p.mine = 2; document.body.append(p)");
        r.Script("document.querySelector('iframe').remove()");
        Assert.Equal("true 2 in the frame", r.Eval("(document.body.lastChild === p) + ' ' + document.body.lastChild.mine + ' ' + p.textContent"));
    }

    [Fact]
    public void The_registry_of_an_adopted_node_is_the_one_its_new_window_names()
    {
        Rig r = new Rig().Page("/a", "<p>child</p>").Start("<iframe src=/a></iframe>");
        r.Script("window.el = document.createElement('div'); frames[0].document.body.append(el)");
        Assert.Equal("true", r.Eval("String(el.customElementRegistry === frames[0].customElements)"));
    }

    [Fact]
    public void A_dropped_node_is_collected_with_its_wrapper()
    {
        var env = new Env(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<body></body>"));
        var (node, wrapper) = MakeAndDrop(env);
        Collect();
        env.Page.Dom!.Sweep();
        Assert.False(node.IsAlive);
        Assert.False(wrapper.IsAlive);
        GC.KeepAlive(env);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) MakeAndDrop(Env env)
    {
        env.Script("window.gone = document.createElement('div'); gone.mine = 1; gone.append(document.createElement('b'))");
        var weak = Weak(env.Page, "gone");
        env.Script("delete window.gone");
        return weak;
    }

    private static (WeakReference, WeakReference) Weak(ScriptingContext page, string expression)
    {
        JsValue value = page.Realm.Js.Evaluate(expression);
        Assert.True(WebRealm.TryUnwrap<Node>(value, out var node));
        return (new WeakReference(node), new WeakReference(value.AsObject));
    }

    [Fact]
    public void The_nodes_of_a_closed_page_are_collected()
    {
        var (node, wrapper) = LoadAndClose();
        Collect();
        Assert.False(node.IsAlive);
        Assert.False(wrapper.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) LoadAndClose()
    {
        Rig r = new Rig().Start("<p>text</p>");
        r.Script("document.body.firstChild.mine = 1");
        var weak = Weak(r.Main.ActiveContext, "document.body.firstChild");
        r.Main.Close();
        return weak;
    }

    [Fact]
    public void The_nodes_of_a_removed_frame_are_collected()
    {
        Rig r = new Rig().Page("/a", "<p>child</p>").Start("<iframe src=/a></iframe>");
        var (node, wrapper) = ReadAndRemove(r);
        r.Settle();
        Collect();
        Assert.False(node.IsAlive);
        Assert.False(wrapper.IsAlive);
        GC.KeepAlive(r);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (WeakReference, WeakReference) ReadAndRemove(Rig r)
    {
        r.Script("frames[0].document.body.firstChild.mine = 1");
        var weak = Weak(r.Main.Children[0].ActiveContext, "document.body.firstChild");
        r.Script("document.querySelector('iframe').remove()");
        return weak;
    }
}
