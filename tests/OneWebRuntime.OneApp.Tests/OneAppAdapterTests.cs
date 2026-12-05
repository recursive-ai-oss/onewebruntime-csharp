using OnePlatform;
using OneApp;
using OneUI.Components;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Proxies;
using Xunit;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A headless OneApp window with the web runtime attached, driven turn by turn.</summary>
internal sealed class TestWindow : IDisposable
{
    private TestWindow(AppHost host, OneAppWebRuntime web, Component root)
    {
        Host = host;
        Web = web;
        Root = root;
    }

    public AppHost Host { get; }

    public OneAppWebRuntime Web { get; }

    public Component Root { get; }

    public static TestWindow Start(Component root, ComponentRegistry? components = null, Action<OneAppWebRuntime>? beforeStart = null)
    {
        Registration.Ensure();
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Components = components ?? new ComponentRegistry() });
        beforeStart?.Invoke(web);
        AppHost host = new AppOptions(root) { Backend = PlatformBackendKind.Headless, UseGpu = false }.CreateHost(web);
        host.Step(0);
        return new TestWindow(host, web, root);
    }

    public void Settle()
    {
        for (int i = 0; i < 5; i++)
        {
            Host.Step(0);
        }
    }

    public string Eval(string script)
    {
        var engine = Web.Web.Script.Engine;
        string result = engine.ToDisplayString(engine.Evaluate(script));
        Settle();
        return result;
    }

    public void Dispose()
    {
        Web.Dispose();
        Host.Dispose();
    }
}

public sealed class OneAppAdapterTests
{
    [Fact]
    public void A_typed_proxy_is_the_documents_element_in_both_languages()
    {
        using var w = TestWindow.Start(new Probe());
        var probe = (Probe)w.Root;
        PlayerElement proxy = probe.Player.Proxy;
        Assert.Same(proxy, w.Web.Web.Document.GetElementById("player"));
        w.Web.Web.RunScript("window.__same = (el) => el === document.getElementById('player');");
        Assert.True(JsBridge.Invoke<bool>(w.Web.Web.Window, "__same", [proxy]));
        // The tag with no registered class is the plain element, still one object.
        Element ping = w.Web.Web.Document.GetElementById("ping")!;
        Assert.Same(ping, w.Web.Web.Document.QuerySelector("x-ping"));
    }

    [Fact]
    public void State_bound_in_markup_sets_the_script_properties_with_their_types()
    {
        using var w = TestWindow.Start(new Probe());
        var probe = (Probe)w.Root;
        probe.Level = 3;
        probe.Muted = true;
        probe.Label = "second";
        w.Settle();
        Assert.Equal("number:3|boolean:true|string:second", w.Eval("const p = document.getElementById('player'); typeof p.level + ':' + p.level + '|' + typeof p.muted + ':' + p.muted + '|' + typeof p.label + ':' + p.label"));
        Assert.Equal(3, probe.Player.Proxy.Level);
        Assert.Equal("second", probe.Player.Proxy.Label);
        // An untyped element has no proxy: its markup attribute stays an attribute.
        Assert.Equal("second", w.Web.Web.Document.GetElementById("ping")!.GetAttribute("label"));
    }

    [Fact]
    public void An_event_dispatched_by_script_reaches_each_handler_in_the_markup_once()
    {
        using var w = TestWindow.Start(new Probe());
        var probe = (Probe)w.Root;
        w.Eval("document.getElementById('ping').dispatchEvent(new CustomEvent('ping', { bubbles: true }))");
        Assert.Equal(1, probe.Pings);
        // The listener on the ancestor sees the event bubble up from the element.
        Assert.Equal(1, probe.OuterPings);
        w.Eval("document.getElementById('ping').dispatchEvent(new CustomEvent('ping'))");
        Assert.Equal(2, probe.Pings);
        Assert.Equal(1, probe.OuterPings);
    }

    [Fact]
    public void A_standard_event_made_by_script_reaches_a_handler_once()
    {
        using var w = TestWindow.Start(new Probe());
        var probe = (Probe)w.Root;
        w.Eval("document.getElementById('plain').click()");
        Assert.Equal(1, probe.Clicks);
    }

    [Fact]
    public void The_proxy_of_a_removed_element_is_disposed()
    {
        using var w = TestWindow.Start(new Probe());
        var probe = (Probe)w.Root;
        RowElement row = probe.Row.Proxy;
        Assert.False(row.Disposed);
        probe.ShowRow = false;
        w.Settle();
        Assert.True(row.Disposed);
        Assert.Null(w.Web.Web.Document.GetElementById("row"));
    }

    [Fact]
    public void A_OneUI_component_defined_as_a_custom_element_is_made_by_script()
    {
        var components = new ComponentRegistry();
        using var w = TestWindow.Start(new Plain(), components, web => web.Define("x-greeter", () => new Greeter(), o => o.StringParam("who", (c, v) => c.Who = v)));
        Assert.Equal("1", w.Eval("const g = document.createElement('x-greeter'); g.id = 'g'; g.setAttribute('who', 'Ada'); document.body.append(g); '1'"));
        var element = Assert.IsType<OneUiElement>(w.Web.Web.Document.GetElementById("g"));
        Assert.IsType<Greeter>(element.Component);
        Assert.Equal("Hi Ada", element.ShadowRoot!.QuerySelector(".hi")!.TextContent);
        w.Eval("document.getElementById('g').setAttribute('who', 'Grace')");
        Assert.Equal("Hi Grace", element.ShadowRoot!.QuerySelector(".hi")!.TextContent);
        // Markup in the page upgrades to the component too (HTML 4.13.4), and a moved element keeps its component.
        w.Eval("const h = document.createElement('div'); h.innerHTML = '<x-greeter id=\"h\" who=\"Lin\"></x-greeter>'; document.body.append(h); '1'");
        Assert.Equal("Hi Lin", ((Element)w.Web.Web.Document.GetElementById("h")!).ShadowRoot!.QuerySelector(".hi")!.TextContent);
        Component before = element.Component!;
        w.Eval("const e = document.getElementById('g'); document.body.prepend(e); '1'");
        Assert.Same(before, element.Component);
        w.Eval("document.getElementById('g').remove()");
        Assert.Null(element.Component);
    }

    [Fact]
    public void Two_windows_have_separate_realms()
    {
        using var first = TestWindow.Start(new Probe());
        var second = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Components = new ComponentRegistry() });
        var secondProbe = new Probe();
        AppWindow window = first.Host.OpenWindow(new AppWindowOptions(secondProbe).UseWebRuntime(second)).UseWebRuntime(second);
        first.Host.Step(0);
        Assert.NotSame(first.Web.Web.Window, second.Web.Window);
        first.Eval("window.owner = 'first'; document.getElementById('player').level = 1; '1'");
        second.Web.RunScript("window.owner = 'second'; document.getElementById('player').level = 2;");
        first.Settle();
        Assert.Equal("first", first.Eval("window.owner"));
        Assert.Equal(1, ((Probe)first.Root).Player.Proxy.Level);
        Assert.Equal(2, secondProbe.Player.Proxy.Level);
        Assert.Equal("second", second.Web.Script.Engine.ToDisplayString(second.Web.Script.Engine.Evaluate("window.owner")));
        // Each window's element is its own: the second window's id is not found through the first.
        Assert.NotSame(first.Web.Web.Document.GetElementById("player"), secondProbe.Player.Proxy);
        window.Close();
        second.Dispose();
    }

    [Fact]
    public void An_existing_Setup_still_runs_and_the_options_are_not_changed()
    {
        int setups = 0;
        var web = new OneAppWebRuntime(new OneAppWebRuntimeOptions { Components = new ComponentRegistry() });
        var options = new AppOptions(new Plain()) { Backend = PlatformBackendKind.Headless, UseGpu = false, Setup = _ => setups++ };
        AppOptions wired = options.UseWebRuntime(web);
        Assert.Null(options.ElementInterop);
        Assert.Same(web, wired.ElementInterop);
        using var host = AppHost.Create(wired).UseWebRuntime(web);
        host.Step(0);
        Assert.Equal(1, setups);
        Assert.Throws<InvalidOperationException>(() => wired.UseWebRuntime(new OneAppWebRuntime(new OneAppWebRuntimeOptions())));
        web.Dispose();
    }

    [Fact]
    public void A_window_that_never_uses_script_creates_no_script_environment()
    {
        using var w = TestWindow.Start(new Plain());
        ((Plain)w.Root).Text = "changed";
        w.Settle();
        Assert.False(w.Web.HasScript);
        Assert.Equal("changed", w.Host.TextOf("t"));
    }

    [Fact]
    public void The_monospace_keyword_measures_with_the_packaged_monospace_face()
    {
        // CSS Fonts 4 section 3.1: generic families name a face; editors measure a character from monospace text, so 27 characters at 14px are 27 equal advances.
        using var w = TestWindow.Start(new Plain());
        double Width(string family) => double.Parse(w.Eval("(function(){var s=document.createElement('span');s.style.cssText='position:absolute;white-space:pre;font-size:14px;font-family:" + family + "';s.textContent='abc def ghi jkl mno pqr stu';document.body.appendChild(s);var x=s.getBoundingClientRect().width;s.remove();return x})()"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(Width("monospace"), 27 * 8.3, 27 * 8.5);
        Assert.Equal(Width("monospace"), Width("Courier New"), 3);
        Assert.True(Width("sans-serif") < Width("monospace"));
    }
}
