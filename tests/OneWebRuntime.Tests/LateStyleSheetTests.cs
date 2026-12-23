using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// A linked sheet that arrives after the page was styled restyles what it changes, and nothing else is computed again.
public sealed class LateStyleSheetTests
{
    private const string Page = "<!doctype html><html><head><style>.a { margin: 1px }</style></head><body><p id=a class=a>a</p><p id=b class=b>b</p></body></html>";

    private static (Env Env, Document Document, Window Window) Open(TestResolver resolver)
    {
        var env = new Env(MutableDocument.Parse(Page), resolver);
        DomHost host = env.Page.Dom!;
        host.MakeCurrent();
        _ = host.Styles;
        return (env, (Document)host.Wrap(host.Document.Root)!, env.Page.WindowObject);
    }

    private static void Link(Env env, string href) =>
        env.Script($"{{ const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = '{href}'; l.onload = () => log('load {href}'); document.head.append(l) }}");

    [Fact]
    public void A_late_sheet_restyles_only_what_it_matches()
    {
        var resolver = new TestResolver().Add("https://app.test/late.css", ".b { color: navy }", "text/css");
        (Env env, Document document, Window window) = Open(resolver);
        DomHost host = env.Page.Dom!;
        Element a = document.GetElementById("a")!;
        Element b = document.GetElementById("b")!;
        var before = host.Styles.GetComputedStyle(a, null);
        Assert.Equal("rgb(0, 0, 0)", window.GetComputedStyle(b).GetPropertyValue("color"));

        Link(env, "late.css");
        env.RunUntil(() => env.Log.Count == 1);

        Assert.Equal("rgb(0, 0, 128)", window.GetComputedStyle(b).GetPropertyValue("color"));
        Assert.Same(before, host.Styles.GetComputedStyle(a, null));
    }

    [Fact]
    public void Imports_of_a_late_sheet_and_of_a_style_element_apply_when_they_arrive()
    {
        var resolver = new TestResolver().Add("https://app.test/late.css", "@import 'in.css';", "text/css")
            .Add("https://app.test/in.css", ".b { color: navy }", "text/css")
            .Add("https://app.test/more.css", ".a { color: red }", "text/css");
        (Env env, Document document, Window window) = Open(resolver);
        Element a = document.GetElementById("a")!;
        Element b = document.GetElementById("b")!;
        Assert.Equal("rgb(0, 0, 0)", window.GetComputedStyle(b).GetPropertyValue("color"));

        Link(env, "late.css");
        env.RunUntil(() => env.Log.Count == 1);
        Assert.Equal("rgb(0, 0, 128)", window.GetComputedStyle(b).GetPropertyValue("color"));

        env.Script("{ const s = document.createElement('style'); s.textContent = '@import \"more.css\";'; document.head.append(s) }");
        env.RunUntil(() => window.GetComputedStyle(a).GetPropertyValue("color") == "rgb(255, 0, 0)");
    }

    [Fact]
    public void A_late_sheet_follows_its_link_and_the_edits_of_script()
    {
        var resolver = new TestResolver().Add("https://app.test/one.css", ".b { color: navy }", "text/css")
            .Add("https://app.test/two.css", ".b { color: red }", "text/css");
        (Env env, Document document, Window window) = Open(resolver);
        Element b = document.GetElementById("b")!;
        string Color() => window.GetComputedStyle(b).GetPropertyValue("color");
        Link(env, "one.css");
        env.RunUntil(() => env.Log.Count == 1);
        Assert.Equal("rgb(0, 0, 128)", Color());

        env.Script("const l = document.querySelector('link'); l.sheet.insertRule('.b { color: green }', 1)");
        Assert.Equal("rgb(0, 128, 0)", Color());
        env.Script("l.media = 'all'");
        Assert.Equal("rgb(0, 128, 0)", Color());
        env.Script("l.media = 'print'");
        Assert.Equal("rgb(0, 0, 0)", Color());
        env.Script("l.media = ''; l.sheet.disabled = true");
        Assert.Equal("rgb(0, 0, 0)", Color());
        env.Script("l.sheet.disabled = false");
        Assert.Equal("rgb(0, 128, 0)", Color());
        env.Script("l.setAttribute('disabled', '')");
        Assert.Equal("rgb(0, 0, 0)", Color());
        env.Script("l.removeAttribute('disabled')");
        Assert.Equal("rgb(0, 128, 0)", Color());
        env.Script("l.href = 'two.css'");
        env.RunUntil(() => Color() == "rgb(255, 0, 0)");
        env.Script("l.rel = 'next'");
        Assert.Equal("rgb(0, 0, 0)", Color());
        env.Script("l.rel = 'stylesheet'");
        Assert.Equal("rgb(255, 0, 0)", Color());
        env.Script("l.remove()");
        Assert.Equal("rgb(0, 0, 0)", Color());
        env.Script("document.head.append(l)");
        Assert.Equal("rgb(255, 0, 0)", Color());
    }
}
