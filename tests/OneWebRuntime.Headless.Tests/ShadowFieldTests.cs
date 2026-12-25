using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class ShadowFieldTests
{
    private const string Body = """
        <!doctype html><style>body{margin:0}</style><x-f id=f></x-f><input id=o>
        <script>
        window.n = 0; document.addEventListener('selectionchange', () => n++);
        const r = f.attachShadow({mode: 'open'}); r.innerHTML = '<input id=i style="display:block;width:100px;height:20px;margin:0;border:0;padding:0">';
        </script>
        """;

    private static string Js(HeadlessPage page, string s) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(s)));

    [Theory]
    [InlineData("click")]
    [InlineData("focus")]
    public void A_text_field_in_a_shadow_tree_takes_focus_without_a_stream_of_events(string how)
    {
        using HeadlessPage page = Pages.Open(Body);
        page.RunUntilIdle();
        if (how == "click")
        {
            page.Interact(i => i.ClickAt(5, 5));
        }
        else
        {
            Js(page, "f.shadowRoot.querySelector('input').focus()");
        }
        page.AdvanceTime(200);
        string state = Js(page, "document.activeElement.id + ' ' + f.shadowRoot.activeElement?.id + ' ' + (n < 4) + ' ' + n");
        Assert.StartsWith("f i true", state);
    }

    [Fact]
    public void Blurring_a_delegating_host_lets_the_field_inside_take_focus_again()
    {
        // HTML "unfocusing steps": blur() on a host that delegates focus blurs what has focus in its shadow tree.
        using HeadlessPage page = Pages.Open("""
            <!doctype html><style>body{margin:0}</style><x-f id=f></x-f>
            <script>
            const r = f.attachShadow({mode: 'open', delegatesFocus: true}); r.innerHTML = '<input style="display:block;width:100px;height:20px;margin:0;border:0;padding:0">';
            const i = r.querySelector('input'); window.log = []; for (const t of ['focus','blur']) i.addEventListener(t, () => log.push(t));
            </script>
            """);
        page.RunUntilIdle();
        page.Interact(i => i.ClickAt(5, 5));
        page.Interact(i => i.TypeText("ab"));
        page.AdvanceTime(200);
        Assert.Equal("BODY", Js(page, "log.length = 0; document.activeElement.blur(); document.activeElement.tagName"));
        Assert.Equal("f true blur,focus", Js(page, "f.focus(); document.activeElement.id + ' ' + (r.activeElement === i) + ' ' + log.join()"));
        page.Interact(i => i.TypeText("cd"));
        page.AdvanceTime(200);
        Assert.Equal("abcd", Js(page, "i.value"));
    }

    [Theory]
    [InlineData("<x-f id=f></x-f><script>const r = f.attachShadow({mode: 'open'}); r.innerHTML = '<input value=hello style=display:block;width:100px;height:20px;margin:0;border:0;padding:0>'; window.field = r.firstChild;</script>")]
    [InlineData("<iframe style='display:block;border:0;width:200px;height:100px' srcdoc=\"<body style=margin:0><input value=hello style=display:block;width:100px;height:20px;margin:0;border:0;padding:0><script>parent.field = document.body.firstChild</script>\"></iframe>")]
    public void A_value_set_by_script_in_a_shadow_tree_or_a_frame_is_what_is_edited(string body)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><style>body{margin:0}</style>" + body);
        page.RunUntilIdle();
        page.Interact(i => i.ClickAt(5, 5));
        page.Interact(i => i.PressKey("Home"));
        page.AdvanceTime(200);
        Assert.Equal("bye", Js(page, "field.value = 'bye'; field.value"));
        page.Interact(i => i.TypeText("!"));
        page.AdvanceTime(200);
        Assert.Equal("bye!", Js(page, "field.value"));
        Js(page, "const v = field.value; field.setSelectionRange(0, 0); field.value = ''; field.value = v");
        page.Interact(i => i.TypeText("?"));
        page.AdvanceTime(200);
        Assert.Equal("bye!?", Js(page, "field.value"));
    }
}
