using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RecursiveAI.OneWebRuntime.Headless;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using static RecursiveAI.OneWebRuntime.Headless.Tests.Pages;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>
/// Which clicks on something inside a link follow the link. Each expected value is what a shipping browser does with the same markup: the words
/// are what happened, in alphabetical order, and <c>go</c> is one navigation to the link around the clicked element.
/// </summary>
public class ClickThroughLinkTests
{
    private sealed record Case(string Name, string Markup, string Script, string? Mouse = "=", string? Keys = null, string Listen = "");

    // {0} is the link's address. The element with data-t is the one clicked. A null Mouse is not clicked with the pointer; Keys is what Enter and
    // Space do, null where the element does not take the focus.
    private static readonly Case[] Cases =
    [
        new("button", "<a href={0}><button data-t>b</button></a>", "go", Keys: "go"),
        new("type-button", "<a href={0}><button type=button data-t>b</button></a>", "go", Keys: "go"),
        new("type-submit", "<a href={0}><button type=submit data-t>b</button></a>", "go", Keys: "go"),
        new("type-reset", "<a href={0}><button type=reset data-t>b</button></a>", "go", Keys: "go"),
        new("in-button", "<a href={0}><button><span data-t>s</span></button></a>", "go"),
        new("form-button", "<form><a href={0}><button data-t>b</button></a></form>", "submit", Keys: "submit"),
        new("form-type-button", "<form><a href={0}><button type=button data-t>b</button></a></form>", "go", Keys: "go"),
        new("form-reset", "<form><a href={0}><button type=reset data-t>b</button></a></form>", "reset", Keys: "reset"),
        new("form-in-link", "<a href={0}><form><button data-t>b</button></form></a>", "submit", Keys: "submit"),
        new("form-in-link-button", "<a href={0}><form><button type=button data-t>b</button></form></a>", "go", Keys: "go"),
        new("disabled", "<a href={0}><button data-t disabled>b</button></a>", ""),
        new("disabled-checkbox", "<a href={0}><input type=checkbox data-t disabled></a>", ""),
        new("in-disabled", "<a href={0}><button disabled><span data-t>s</span></button></a>", "go", Mouse: ""),
        new("popover", "<a href={0}><button popovertarget=pop data-t>b</button></a>", "go pop", Keys: "go pop"),
        new("popover-missing", "<a href={0}><button popovertarget=none data-t>b</button></a>", "go", Keys: "go"),
        new("popover-input", "<a href={0}><input type=button value=b popovertarget=pop data-t></a>", "go pop", Keys: "go pop"),
        new("form-popover", "<form><a href={0}><button popovertarget=pop data-t>b</button></a></form>", "submit", Keys: "submit"),
        new("command", "<a href={0}><button commandfor=pop command=toggle-popover data-t>b</button></a>", "command go pop", Keys: "command go pop"),
        new("command-custom", "<a href={0}><button type=button commandfor=pop command=--x data-t>b</button></a>", "command go", Keys: "command go"),
        new("command-invalid", "<a href={0}><button commandfor=pop command=no data-t>b</button></a>", "go", Keys: "go"),
        new("input-button", "<a href={0}><input type=button value=b data-t></a>", "go", Keys: "go"),
        new("input-submit", "<a href={0}><input type=submit value=b data-t></a>", "go", Keys: "go"),
        new("input-reset", "<a href={0}><input type=reset value=b data-t></a>", "go", Keys: "go"),
        new("input-image", "<a href={0}><input type=image alt=b style='width:30px;height:20px' data-t></a>", "go", Keys: "go"),
        new("form-input-submit", "<form><a href={0}><input type=submit data-t></a></form>", "submit", Keys: "submit"),
        new("form-input-reset", "<form><a href={0}><input type=reset data-t></a></form>", "reset", Keys: "reset"),
        new("form-input-image", "<form><a href={0}><input type=image alt=b style='width:30px;height:20px' data-t></a></form>", "submit", Keys: "submit"),
        new("checkbox", "<a href={0}><input type=checkbox data-t></a>", ""),
        new("radio", "<a href={0}><input type=radio data-t></a>", ""),
        new("text", "<a href={0}><input data-t></a>", "go"),
        new("textarea", "<a href={0}><textarea data-t></textarea></a>", "go"),
        new("hidden", "<a href={0}><input type=hidden data-t></a>", "go", Mouse: null),
        new("label", "<a href={0}><label data-t>l</label></a>", "go"),
        new("label-in", "<a href={0}><label><span data-t>l</span></label></a>", "go"),
        new("label-for-unlabelable", "<a href={0}><label for=pop data-t>l</label></a>", "go"),
        new("label-for-checkbox", "<a href={0}><label for=other-box data-t>l</label></a>", "other"),
        new("label-for-button", "<a href={0}><label for=other-button data-t>l</label></a>", "other"),
        new("label-for-text", "<a href={0}><label for=other-text data-t>l</label></a>", "other"),
        new("label-for-disabled", "<a href={0}><label for=other-disabled data-t>l</label></a>", ""),
        new("label-checkbox", "<a href={0}><label><span data-t>l</span><input type=checkbox></label></a>", ""),
        new("label-disabled", "<a href={0}><label><span data-t>l</span><input disabled></label></a>", ""),
        // The renderer replaces the control's behaviour on a pointer click on a label, so these two are clicked from script only.
        new("label-button", "<a href={0}><label><span data-t>l</span><button type=button>b</button></label></a>", "go", Mouse: null),
        new("label-text", "<a href={0}><label><span data-t>l</span><input></label></a>", "go", Mouse: null),
        new("label-own-textarea", "<a href={0}><label><textarea data-t></textarea></label></a>", "go"),
        new("button-in-label", "<a href={0}><label>l<button type=button data-t>b</button></label></a>", "go", Keys: "go"),
        new("summary", "<a href={0}><details><summary data-t>s</summary>x</details></a>", "details", Keys: "details"),
        new("summary-alone", "<a href={0}><summary data-t>s</summary></a>", "go"),
        new("summary-second", "<a href={0}><details><summary>a</summary><summary data-t>s</summary></details></a>", "go", Mouse: null),
        new("button-in-summary", "<a href={0}><details><summary><button type=button data-t>b</button></summary>x</details></a>", "go", Keys: "go"),
        new("prevent-on-button", "<a href={0}><button type=button data-t>b</button></a>", "", Keys: "", Listen: "t.onclick = e => e.preventDefault()"),
        new("prevent-on-link", "<a href={0}><button type=button data-t>b</button></a>", "", Keys: "", Listen: "a.onclick = e => e.preventDefault()"),
        new("stop", "<a href={0}><button type=button data-t>b</button></a>", "go", Keys: "go", Listen: "t.onclick = e => e.stopImmediatePropagation()"),
        new("prevent-on-label", "<a href={0}><label data-t>l</label></a>", "", Listen: "t.onclick = e => e.preventDefault()"),
        new("stop-on-label", "<a href={0}><label data-t>l</label></a>", "go", Listen: "t.onclick = e => e.stopPropagation()"),
        new("becomes-submit", "<form><a href={0}><button type=button data-t>b</button></a></form>", "submit", Keys: "submit", Listen: "t.onclick = () => t.type = 'submit'"),
        new("becomes-button", "<form><a href={0}><button data-t>b</button></a></form>", "go", Keys: "go", Listen: "t.onclick = () => t.type = 'button'"),
        new("disabled-on-click", "<a href={0}><button type=button data-t>b</button></a>", "go", Keys: "go", Listen: "t.onclick = () => t.disabled = true"),
        new("removed-on-click", "<a href={0}><button type=button data-t>b</button></a>", "go", Keys: "go", Listen: "t.onclick = () => t.remove()"),
        new("address-set-on-toggle", "<a href=/unused><button popovertarget=pop data-t>b</button></a>", "go pop", Keys: "go pop",
            Listen: "pop.addEventListener('beforetoggle', () => a.href = a.parentNode.dataset.go, { once: true })"),
        // The parser closes a link when another one starts inside it, so a link in a link is put together by script.
        new("inner-link", "<a href=/unused><button type=button data-t>b</button></a>", "go", Keys: "go",
            Listen: "const i = document.createElement('a'); i.href = c.dataset.go; i.append(t); a.append(i)"),
        new("inner-link-without-address", "<a href={0}><button type=button data-t>b</button></a>", "go", Keys: "go",
            Listen: "const i = document.createElement('a'); i.append(t); a.append(i)"),
        new("shadow-button", "<a href={0}><div></div></a>", "go", Keys: "go",
            Listen: "const r = a.firstChild.attachShadow({ mode: 'closed' }); r.innerHTML = '<button type=button>b</button>'; t = r.firstChild"),
        new("slotted-button", "<div><button type=button data-t>b</button></div>", "go", Keys: "go",
            Listen: "const h = c.firstChild; h.attachShadow({ mode: 'open' }).innerHTML = '<a href=' + c.dataset.go + '><slot></slot></a>'"),
        new("made-event", "<a href={0}><button type=button data-t>b</button></a>", "go", Mouse: null,
            Listen: "t.click = () => t.dispatchEvent(new MouseEvent('click', { bubbles: true }))"),
        new("event-that-does-not-bubble", "<a href={0}><button type=button data-t>b</button></a>", "", Mouse: null,
            Listen: "t.click = () => t.dispatchEvent(new MouseEvent('click'))"),
        // The popups these controls open would take the next click, so they come last and only script clicks the select.
        new("color", "<a href={0}><input type=color data-t></a>", ""),
        new("file", "<a href={0}><input type=file data-t></a>", ""),
        new("select", "<a href={0}><select data-t><option>a</option></select></a>", "go", Mouse: null),
    ];

    private sealed class Policy : INavigationPolicy
    {
        public List<string> Asked { get; } = [];

        public NavigationDecision Decide(NavigationRequest request)
        {
            Asked.Add(request.Url.AbsolutePath);
            return NavigationDecision.Cancel;
        }
    }

    [Theory]
    [InlineData("script")]
    [InlineData("mouse")]
    [InlineData("Enter")]
    [InlineData(" ")]
    public void A_click_inside_a_link_follows_it_when_nothing_else_takes_it(string how)
    {
        var policy = new Policy();
        var body = string.Concat(Cases.Select((c, i) => $"<div id=c{i} data-go=/go/{i}>{c.Markup.Replace("{0}", "/go/" + i)}</div>"));
        var listeners = string.Concat(Cases.Select((c, i) =>
            $"{{ const c = document.getElementById('c{i}'), a = c.querySelector('a'); let t = c.querySelector('[data-t]'); {c.Listen}; targets.push(t); }}\n"));
        var files = new MapResolver().Add("/index.html", body + """
            <div id=pop popover>p</div><input type=checkbox id=other-box><button type=button id=other-button>o</button><input id=other-text><input id=other-disabled disabled>
            <script>
            var log = [], targets = [];
            for (const name of ['submit', 'reset']) addEventListener(name, e => { log.push(name); e.preventDefault(); }, true);
            pop.addEventListener('command', () => log.push('command'));
            pop.addEventListener('beforetoggle', e => { if (e.newState === 'open') log.push('pop'); });
            for (const id of ['other-box', 'other-button', 'other-text']) document.getElementById(id).onclick = () => log.push('other');
            document.addEventListener('toggle', e => { if (e.target.localName === 'details') log.push('details'); }, true);
            """ + listeners + "</script>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Root, "index.html"), new HeadlessOptions { Resolver = files, NavigationPolicy = policy, StepBudget = 200_000 });
        page.RunUntilIdle();
        string Eval(string script) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        var wrong = new List<string>();
        for (int i = 0; i < Cases.Length; i++)
        {
            Case c = Cases[i];
            string? expected = how switch { "script" => c.Script, "mouse" => c.Mouse == "=" ? c.Script : c.Mouse, _ => c.Keys };
            if (expected is null)
            {
                continue;
            }
            if (how == "script")
            {
                Eval($"targets[{i}].click()");
            }
            else if (how == "mouse")
            {
                double[] at = Eval($"targets[{i}].scrollIntoView({{ block: 'center' }}), (r => [r.x + Math.min(r.width / 2, 5), r.y + r.height / 2].join(' '))(targets[{i}].getBoundingClientRect())")
                    .Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                page.RunOnLoop(() => page.Input.ClickAt(at[0], at[1]));
            }
            else
            {
                Eval($"targets[{i}].focus()");
                page.RunOnLoop(() => page.Input.PressKey(how));
            }
            page.RunUntilIdle();
            foreach (string path in policy.Asked)
            {
                Eval(path == "/go/" + i ? "log.push('go')" : $"log.push('{path}')");
            }
            policy.Asked.Clear();
            string got = Eval("pop.hidePopover(), log.splice(0).sort().join(' ')");
            page.RunUntilIdle();
            if (got != expected)
            {
                wrong.Add($"{c.Name}: expected '{expected}', got '{got}'");
            }
        }
        Assert.Equal("", string.Join("; ", wrong));
    }

    private sealed class Windows : IWindowHost
    {
        public List<string> Opened { get; } = [];

        public bool AllowsPopups => true;

        public RecursiveAI.OneWebRuntime.Navigation.Navigable? Open(WindowOpenRequest request)
        {
            Opened.Add(request.Url?.AbsolutePath ?? "");
            return null;
        }
    }

    [Fact]
    public void The_link_keeps_its_target_when_followed_for_a_button()
    {
        var windows = new Windows();
        var policy = new Policy();
        var files = new MapResolver().Add("/index.html", "<a href=/new target=_blank><button type=button id=b>b</button></a>");
        using HeadlessPage page = HeadlessPage.Load(new System.Uri(Root, "index.html"), new HeadlessOptions { Resolver = files, Windows = windows, NavigationPolicy = policy });
        page.RunUntilIdle();
        page.RunOnLoop(() => page.Script.Engine.Evaluate("b.click()"));
        page.RunUntilIdle();
        Assert.Equal(["/new"], windows.Opened);
        Assert.Empty(policy.Asked);
    }
}
