using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Releasing dropped nodes must not disturb what the renderer and the platform still keep about them.</summary>
public sealed class NodeSweepHeadlessTests
{
    private const string App = "https://app.test";

    private sealed class Pages(string html) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) =>
            new(new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(request.Url.AbsolutePath == "/" ? html : "<p>frame</p>")))
            {
                Headers = [new KeyValuePair<string, string>("Content-Type", "text/html")],
            });

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private static HeadlessPage Load(string markup)
    {
        HeadlessPage page = HeadlessPage.Load(new Uri(App + "/"), new HeadlessOptions
        {
            Resolver = new Pages("<!doctype html><body style='margin:0'>" + markup),
            Canvas = new OneImageCanvasHost(),
        });
        page.RunUntilIdle();
        return page;
    }

    private static void Script(HeadlessPage page, string source)
    {
        ScriptingContext context = page.Navigable.ActiveContext;
        context.Loop.QueueTask(TaskSource.Miscellaneous, () => context.RunClassicScript("(() => {" + source + "\n})();", "test.js"));
        page.AdvanceTime(1);
    }

    // A collection, then tasks for the loop to find itself idle after.
    private static void Idle(HeadlessPage page)
    {
        for (int i = 0; i < 2; i++)
        {
            for (int k = 0; k < 3; k++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Script(page, string.Empty);
        }
    }

    private static int Nodes(HeadlessPage page) => page.Navigable.ActiveContext.Document!.NodeCount;

    private static string Log(HeadlessPage page) => string.Join("|", page.Console.Select(m => m.Text));

    [Fact]
    public void Canvases_that_were_drawn_and_dropped_do_not_fail_later_drawing()
    {
        using HeadlessPage page = Load(string.Empty);
        page.RenderingUpdate();
        const string Draw = "for (let i = 0; i < 100; i++) { const c = document.createElement('canvas'); document.body.append(c); c.getContext('2d').fillRect(0, 0, 1, 1); c.remove(); }";
        for (int round = 0; round < 6; round++)
        {
            Script(page, Draw);
            Idle(page);
        }

        Script(page, "const c = document.createElement('canvas'); document.body.append(c); c.getContext('2d').fillRect(0, 0, 1, 1); console.log('drawn');");
        page.RenderingUpdate();
        Assert.Equal("drawn", Log(page));
    }

    [Fact]
    public void The_document_of_a_removed_frame_can_still_ask_about_its_frame()
    {
        using HeadlessPage page = Load("<iframe src=f></iframe>");
        Script(page, "const f = document.querySelector('iframe'); globalThis.w = f.contentWindow; globalThis.d = f.contentDocument; f.remove();");
        Idle(page);
        Script(page, "document.body.append(document.createElement('div')); console.log(d.fullscreenEnabled, w.frameElement, d.querySelector('p').textContent);");
        Assert.Equal("false null frame", Log(page));
    }

    [Fact]
    public void A_host_that_keeps_a_removed_frame_can_still_ask_for_its_element()
    {
        using HeadlessPage page = Load("<iframe src=f></iframe>");
        Navigation.Navigable frame = page.RunOnLoop(() => page.Navigable.Children[0]);
        Script(page, "document.querySelector('iframe').remove();");
        int before = Nodes(page);
        Idle(page);
        Assert.Equal("iframe", page.RunOnLoop(() => frame.ContainerElement!.LocalName));
        Assert.Equal(before, Nodes(page));
    }

    [Theory]
    [InlineData("")]
    [InlineData("h.remove();")]
    public void A_node_dropped_while_assigned_to_a_slot_leaves_nothing_to_a_new_node(string detach)
    {
        using HeadlessPage page = Load("<div id=h></div>");
        Script(page, "globalThis.h = document.getElementById('h');" + detach);
        Script(page, "const r = h.attachShadow({ mode: 'open', slotAssignment: 'manual' }); r.innerHTML = '<slot></slot>'; globalThis.s = r.firstChild;"
            + "const kids = []; for (let i = 0; i < 50; i++) { const k = document.createElement('p'); h.append(k); kids.push(k); } s.assign(...kids); h.textContent = '';");
        Idle(page);
        Script(page, "for (let i = 0; i < 200; i++) h.append(document.createElement('b')); s.getRootNode().append(document.createElement('slot')); console.log(s.assignedNodes().length, [...h.children].filter(c => c.assignedSlot).length);");
        Assert.Equal("0 0", Log(page));

        // Assigned elsewhere, they can go.
        int before = Nodes(page);
        Script(page, "s.assign();");
        Idle(page);
        Assert.InRange(Nodes(page), 0, before - 50);
    }

    [Fact]
    public void A_dropped_slot_is_not_replaced_by_a_new_element()
    {
        using HeadlessPage page = Load("<div id=h><p></p></div>");
        Script(page, "globalThis.r = h.attachShadow({ mode: 'open', slotAssignment: 'manual' }); r.innerHTML = '<slot></slot>'.repeat(20);"
            + "globalThis.k = h.firstChild;");
        Script(page, "r.lastChild.assign(k);");
        int before = Nodes(page);
        Script(page, "r.textContent = '';");
        Idle(page);
        Assert.InRange(Nodes(page), 0, before - 1);
        Script(page, "for (let i = 0; i < 100; i++) r.append(document.createElement('slot')); console.log(k.assignedSlot);");
        Assert.Equal("null", Log(page));
    }

    [Theory]
    [InlineData("<style>@keyframes a { to { opacity: 0 } } .x { animation: a 10s }</style><div id=box></div>", "box.innerHTML = '<div class=x>a</div>'.repeat(20);", "box.textContent = '';")]
    [InlineData("<style>.x { transition: opacity 10s } .y { opacity: 0 }</style><div id=box></div>", "box.innerHTML = '<div class=x>a</div>'.repeat(20); box.offsetTop; for (const e of box.children) e.className = 'x y'; box.offsetTop;", "box.textContent = '';")]
    public void An_animating_element_can_be_dropped(string markup, string start, string drop)
    {
        using HeadlessPage page = Load(markup);
        Script(page, "document.addEventListener('animationcancel', () => {});" + start);
        page.AdvanceTime(100);
        int before = Nodes(page);
        Script(page, drop);
        Idle(page);
        Assert.InRange(Nodes(page), 0, before - 1);
        page.AdvanceTime(100);
        Script(page, "console.log(document.getAnimations().length);");
        Assert.Equal("0", Log(page));
    }

    [Fact]
    public void The_element_under_the_pointer_can_be_dropped()
    {
        using HeadlessPage page = Load("<div id=box></div>");
        Script(page, "box.innerHTML = '<div style=\"display:block;width:100px;height:40px\"><i>abc</i></div>';");
        page.RenderingUpdate();
        page.Interact(input =>
        {
            input.MoveTo(10, 10);
            input.PressButton();
        });
        page.AdvanceTime(1);
        int before = Nodes(page);
        Script(page, "box.textContent = '';");
        page.RenderingUpdate();
        Idle(page);
        Script(page, "box.innerHTML = '<b style=\"display:block;height:40px\">x</b>'.repeat(3); document.addEventListener('mouseover', e => console.log(e.target.localName, e.relatedTarget && e.relatedTarget.localName));");
        Idle(page);
        page.Interact(input =>
        {
            input.MoveTo(20, 50);
            input.ReleaseButton();
            input.MoveTo(20, 90);
        });
        page.AdvanceTime(1);
        Idle(page);
        // The three dropped nodes are gone once the pointer has left them: only the six new ones were added.
        Assert.InRange(Nodes(page), 0, before + 3);
        Script(page, "console.log(document.activeElement.localName, String(getSelection()));");
        Assert.DoesNotContain("Error", Log(page), StringComparison.Ordinal);
        Assert.Contains("body", Log(page), StringComparison.Ordinal);
    }

    [Fact]
    public void A_selection_and_a_range_over_nodes_of_dropped_trees_can_still_be_read()
    {
        using HeadlessPage page = Load("<div id=box></div>");
        Script(page, "box.innerHTML = '<div></div>'; const r = box.firstChild.attachShadow({ mode: 'open' }); r.innerHTML = '<p>text</p>';"
            + "getSelection().setBaseAndExtent(r.firstChild.firstChild, 1, r.firstChild.firstChild, 3);"
            + "const d = new DOMParser().parseFromString('<div><p>abc</p></div>', 'text/html'); globalThis.cross = document.createRange(); const x = d.body.firstChild; x.remove(); cross.setStart(x.firstChild.firstChild, 1); cross.setEnd(x.firstChild.firstChild, 2);"
            + "globalThis.walk = document.createNodeIterator(x); walk.nextNode(); walk.nextNode(); walk.nextNode();");
        Script(page, "box.textContent = '';");
        Idle(page);
        Script(page, "box.innerHTML = '<i>n</i>'.repeat(20); const s = getSelection(); console.log(s.rangeCount === 0 || s.anchorNode !== null, String(cross), walk.referenceNode.nodeName);");
        Assert.Equal("true b #text", Log(page));
    }

    // The parser of a script-opened document holds its open elements by place between two writes, so nothing goes until it closes.
    [Fact]
    public void Elements_a_script_drops_while_their_document_is_still_being_written_stay_for_the_parser()
    {
        using HeadlessPage page = Load(string.Empty);
        Script(page, "document.open(); document.write('<!doctype html><body><div><p>a');");
        Script(page, "document.body.textContent = '';");
        Idle(page);
        Script(page, "for (let i = 0; i < 20; i++) document.body.append(document.createElement('b')); document.write('b<i>c</i></p></div><u>d</u>'); document.close();");
        Script(page, "console.log(document.querySelector('u').textContent);");
        Assert.Equal("d", Log(page));
    }
}
