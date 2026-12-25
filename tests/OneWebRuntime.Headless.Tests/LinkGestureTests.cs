using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;
using static RecursiveAI.OneWebRuntime.Headless.Tests.Pages;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Modified and middle clicks on links, and clicks on command buttons. Each expected value is what a shipping browser does.</summary>
public class LinkGestureTests
{
    private sealed class Windows(bool metaTabs = false) : IWindowHost
    {
        public List<string> Opened { get; } = [];

        public bool MetaKeyOpensTabs => metaTabs;

        public RecursiveAI.OneWebRuntime.Navigation.Navigable? Open(WindowOpenRequest request)
        {
            Opened.Add($"{request.Disposition} {request.Url?.AbsolutePath}{request.Url?.Fragment}"
                + (request.NoOpener ? "" : " opener") + (request.Name.Length == 0 ? "" : " named") + (request.NoReferrer ? " noreferrer" : ""));
            return null;
        }
    }

    private sealed class Policy : INavigationPolicy
    {
        public List<string> Asked { get; } = [];

        public NavigationDecision Decide(NavigationRequest request)
        {
            Asked.Add(request.Url.AbsolutePath);
            return NavigationDecision.Cancel;
        }
    }

    private sealed class Rig : System.IDisposable
    {
        public Rig(string markup, bool metaTabs = false)
        {
            Windows = new Windows(metaTabs);
            var files = new MapResolver().Add("/index.html", "<body style='margin:0'><script>var log = [];</script>" + markup);
            Page = HeadlessPage.Load(new System.Uri(Root, "index.html"), new HeadlessOptions { Resolver = files, Windows = Windows, NavigationPolicy = Policy });
            Page.RunUntilIdle();
        }

        public HeadlessPage Page { get; }

        public Windows Windows { get; }

        public Policy Policy { get; } = new();

        public void Dispose() => Page.Dispose();

        public string Eval(string script)
        {
            string result = Page.RunOnLoop(() => Page.Script.Engine.ToDisplayString(Page.Script.Engine.Evaluate(script)));
            Page.RunUntilIdle();
            return result;
        }

        public void Click(string id, PointerButton button = PointerButton.Primary, InputModifiers modifiers = InputModifiers.None)
        {
            double[] at = Eval($"(r => [r.x + Math.min(r.width / 2, 5), r.y + r.height / 2].join(' '))({id}.getBoundingClientRect())")
                .Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            Page.RunOnLoop(() => Page.Input.ClickAt(at[0], at[1], button, 1, modifiers));
            Page.RunUntilIdle();
        }

        public void Key(string id, InputModifiers modifiers)
        {
            Eval($"{id}.focus()");
            Page.RunOnLoop(() => Page.Input.PressKey("Enter", modifiers));
            Page.RunUntilIdle();
        }

        // What happened since the last call: windows asked for, and "here" for a navigation of the page itself.
        public string Took()
        {
            string got = string.Join(", ", Windows.Opened.Concat(Policy.Asked.Select(p => "here " + p)));
            Windows.Opened.Clear();
            Policy.Asked.Clear();
            return got;
        }
    }

    private const InputModifiers Ctrl = InputModifiers.Control, Shift = InputModifiers.Shift, Alt = InputModifiers.Alt, Meta = InputModifiers.Meta;

    [Theory]
    [InlineData(PointerButton.Primary, InputModifiers.None, "here /dest")]
    [InlineData(PointerButton.Primary, Ctrl, "BackgroundTab /dest")]
    [InlineData(PointerButton.Primary, Ctrl | Shift, "ForegroundTab /dest")]
    [InlineData(PointerButton.Primary, Ctrl | Alt, "ForegroundTab /dest")]
    [InlineData(PointerButton.Primary, Shift, "NewWindow /dest")]
    [InlineData(PointerButton.Primary, Shift | Alt, "NewWindow /dest")]
    [InlineData(PointerButton.Primary, Alt, "")]
    [InlineData(PointerButton.Primary, Meta, "here /dest")]
    [InlineData(PointerButton.Auxiliary, InputModifiers.None, "BackgroundTab /dest")]
    [InlineData(PointerButton.Auxiliary, Ctrl, "BackgroundTab /dest")]
    [InlineData(PointerButton.Auxiliary, Shift, "ForegroundTab /dest")]
    [InlineData(PointerButton.Secondary, InputModifiers.None, "")]
    public void A_click_on_a_link_goes_where_its_button_and_modifiers_say(PointerButton button, InputModifiers modifiers, string expected)
    {
        using var rig = new Rig("<a id=t href=/dest target=w rel=opener><span>link</span></a>");
        rig.Click("t", button, modifiers);
        // The target only counts for a plain click, which opens the named window.
        Assert.Equal(expected == "here /dest" ? "Default /dest opener named" : expected, rig.Took());
    }

    [Theory(Skip = "The renderer's click from Enter carries no modifiers, and Control-Enter clicks nothing.")]
    [InlineData(InputModifiers.None, "here /dest")]
    [InlineData(Ctrl, "BackgroundTab /dest")]
    [InlineData(Ctrl | Shift, "ForegroundTab /dest")]
    [InlineData(Shift, "NewWindow /dest")]
    [InlineData(Alt, "")]
    public void Enter_on_a_link_takes_modifiers_like_a_click(InputModifiers modifiers, string expected)
    {
        using var rig = new Rig("<a id=t href=/dest>link</a>");
        rig.Key("t", modifiers);
        Assert.Equal(expected, rig.Took());
    }

    [Fact]
    public void Meta_is_the_tab_key_where_the_host_says_so()
    {
        using var rig = new Rig("<a id=t href=/dest>link</a>", metaTabs: true);
        rig.Click("t", modifiers: Meta);
        Assert.Equal("BackgroundTab /dest", rig.Took());
        rig.Click("t", modifiers: Ctrl);
        Assert.Equal("here /dest", rig.Took());
    }

    [Theory]
    [InlineData("click", "", "BackgroundTab /dest")]
    [InlineData("auxclick", "BackgroundTab /dest", "")]
    [InlineData("mousedown", "BackgroundTab /dest", "BackgroundTab /dest")]
    public void Canceling_an_event_stops_only_the_gesture_it_belongs_to(string type, string control, string middle)
    {
        using var rig = new Rig($"<a id=t href=/dest>link</a><script>t.addEventListener('{type}', e => e.preventDefault())</script>");
        rig.Click("t", modifiers: Ctrl);
        Assert.Equal(control, rig.Took());
        rig.Click("t", PointerButton.Auxiliary);
        Assert.Equal(middle, rig.Took());
    }

    [Theory]
    [InlineData("<a href=/dest><button type=button id=t>b</button></a>", "BackgroundTab /dest", "BackgroundTab /dest")]
    [InlineData("<a href=/dest><input id=t></a>", "BackgroundTab /dest", "BackgroundTab /dest")]
    [InlineData("<a href=/dest><label id=t>l</label></a>", "BackgroundTab /dest", "BackgroundTab /dest")]
    [InlineData("<a href=/dest><input type=checkbox id=t></a>", "", "BackgroundTab /dest")]
    [InlineData("<a href=/dest><details><summary id=t>s</summary>x</details></a>", "", "BackgroundTab /dest")]
    [InlineData("<a id=t>no address</a>", "", "")]
    [InlineData("<a id=t href=#x>fragment</a>", "BackgroundTab /index.html#x", "BackgroundTab /index.html#x")]
    [InlineData("<a id=t href='javascript:void(log.push(1))'>script</a>", "", "")]
    [InlineData("<a id=t href=/dest rel=noreferrer>n</a>", "BackgroundTab /dest noreferrer", "BackgroundTab /dest noreferrer")]
    [InlineData("<div id=t></div><script>t.attachShadow({ mode: 'closed' }).innerHTML = '<a href=/dest>in shadow</a>'</script>", "BackgroundTab /dest", "BackgroundTab /dest")]
    public void Modified_and_middle_clicks_find_the_link_under_them(string markup, string control, string middle)
    {
        using var rig = new Rig(markup);
        rig.Click("t", modifiers: Ctrl);
        Assert.Equal(control, rig.Took());
        rig.Click("t", PointerButton.Auxiliary);
        Assert.Equal(middle, rig.Took());
    }

    [Fact]
    public void A_click_event_made_by_script_needs_a_gesture_to_open_a_window()
    {
        using var rig = new Rig("<a id=t href=/dest>link</a><button id=b onclick=\"t.dispatchEvent(new MouseEvent('click', { shiftKey: true }))\">b</button>");
        rig.Eval("t.dispatchEvent(new MouseEvent('click', { ctrlKey: true }))");
        rig.Eval("t.dispatchEvent(new MouseEvent('auxclick', { button: 1, bubbles: true }))");
        Assert.Equal("", rig.Took());
        rig.Click("b");
        Assert.Equal("NewWindow /dest", rig.Took());
    }

    [Theory]
    [InlineData("commandfor=p command=--x", "", "button false")]
    [InlineData("commandfor=p command=toggle-popover", "", "button false")]
    [InlineData("commandfor=p command=nope", "", "button false")]
    [InlineData("command=--x", "", "button false")]
    [InlineData("commandfor=missing", "", "button false")]
    [InlineData("type=bogus commandfor=p command=--x", "", "button false")]
    [InlineData("commandfor=p command=--x popovertarget=p", "", "button false")]
    [InlineData("type=submit commandfor=p command=--x", "submit", "submit true")]
    [InlineData("type=button commandfor=p command=--x", "command", "button false")]
    [InlineData("type=reset commandfor=p command=--x", "reset", "reset false")]
    public void A_command_button_in_a_form_submits_only_when_its_type_says_so(string attributes, string expected, string reflected)
    {
        using var rig = new Rig($$"""
            <form><button id=t {{attributes}}>b</button></form><div id=p popover>p</div>
            <script>
            for (const n of ['submit', 'reset', 'command', 'toggle']) addEventListener(n, e => { log.push(n); e.preventDefault(); }, true);
            </script>
            """);
        rig.Eval("t.click()");
        Assert.Equal(expected, rig.Eval("log.join(' ')"));
        Assert.Equal(reflected, rig.Eval("[t.type, t.willValidate].join(' ')"));
        // A host that turns a submit event of the renderer into a submission gets no further than this.
        Assert.Equal(expected == "submit" ? "submitted" : "TypeError", rig.Eval("try { document.forms[0].requestSubmit(t); 'submitted' } catch (e) { e.name }"));
    }

    [Fact]
    public void A_command_button_in_a_form_leaves_a_link_around_the_form_to_be_followed()
    {
        using var rig = new Rig("<a href=/dest><form><button id=t commandfor=p command=--x>b</button></form></a><div id=p></div>");
        rig.Click("t");
        Assert.Equal("here /dest", rig.Took());
    }

    private const string Popovers = "toggle-popover show-popover hide-popover";

    [Theory]
    [InlineData("<div id=p></div>", Popovers + " --x")]
    [InlineData("<div id=p popover></div>", Popovers + " --x")]
    [InlineData("<x-y id=p></x-y>", Popovers + " --x")]
    [InlineData("<dialog id=p></dialog>", Popovers + " show-modal close request-close --x")]
    [InlineData("<svg id=p></svg>", "--x")]
    [InlineData("<math id=p></math>", "--x")]
    public void A_built_in_command_fires_only_on_an_element_it_is_for(string target, string expected)
    {
        using var rig = new Rig("<button id=b commandfor=p></button>" + target);
        string fired = rig.Eval("""
            const fired = []; p.addEventListener('command', e => { e.preventDefault(); fired.push(b.getAttribute('command')); });
            for (const c of ['toggle-popover', 'show-popover', 'hide-popover', 'show-modal', 'close', 'request-close', 'toggle', '--x']) { b.setAttribute('command', c); b.click(); }
            fired.join(' ')
            """);
        Assert.Equal(expected, fired);
    }

    [Fact]
    public void A_select_in_a_link_follows_it_on_the_click_that_opens_it_and_not_again()
    {
        using var rig = new Rig("<a href=/dest><select id=t><option>aaaa</option><option>b</option></select></a><p id=o style='margin-top:200px'>outside</p>");
        rig.Click("t");
        Assert.Equal("here /dest", rig.Took());
        rig.Click("o");
        Assert.Equal("", rig.Took());
    }

    [Fact]
    public void A_select_in_a_link_takes_tab_gestures_but_not_Enter()
    {
        using var rig = new Rig("<a href=/dest><select id=t><option>aaaa</option></select></a>");
        rig.Key("t", InputModifiers.None);
        Assert.Equal("", rig.Took());
        rig.Page.RunOnLoop(() => rig.Page.Input.PressKey("Escape"));
        rig.Click("t", PointerButton.Auxiliary);
        Assert.Equal("BackgroundTab /dest", rig.Took());
        rig.Click("t", modifiers: Ctrl);
        Assert.Equal("BackgroundTab /dest", rig.Took());
    }
}
