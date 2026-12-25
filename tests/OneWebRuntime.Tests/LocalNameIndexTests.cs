using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The base URL and the title follow the tree without a walk of it at each read.</summary>
public sealed class LocalNameIndexTests
{
    private static string Eval(Env env, string source) => env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate(source));

    [Fact]
    public void Reading_link_addresses_between_other_changes_walks_the_tree_once()
    {
        var env = new Env(MutableDocument.Parse("<html><head><base href='https://a.test/x/'></head><body><a href=y id=a>y</a></body></html>"));
        Assert.Equal("https://a.test/x/y", Eval(env, "var a = document.getElementById('a'); a.href"));
        for (int i = 0; i < 5; i++)
        {
            Eval(env, "document.body.appendChild(document.createElement('div')).id = 'd'; a.setAttribute('class', 'c');");
            Assert.Equal("https://a.test/x/y", Eval(env, "a.href"));
        }

        Assert.Equal(1, env.Page.DocumentObject!.BaseElements.Rebuilds);
    }

    [Fact]
    public void Every_way_of_changing_a_base_element_changes_the_base_address()
    {
        var env = new Env(MutableDocument.Parse("<html><head></head><body><a href=y id=a>y</a></body></html>"));
        Eval(env, "var a = document.getElementById('a'), b = document.createElement('base'), h = document.head;");
        string Base(string change) => Eval(env, change + "; document.baseURI");
        string own = Base("0");
        Assert.Equal("https://one.test/", Base("b.href = 'https://one.test/'; h.appendChild(b)"));
        Assert.Equal("https://two.test/", Base("b.setAttribute('href', 'https://two.test/')"));
        Assert.Equal(own, Base("b.remove()"));
        Assert.Equal("https://two.test/", Base("var w = document.createElement('div'); w.appendChild(b); document.body.appendChild(w)"));
        Assert.Equal(own, Base("w.remove()"));
        Assert.Equal("https://three.test/", Base("h.innerHTML = '<base href=https://three.test/>'"));
        Assert.Equal("https://four.test/", Base("var c = document.createElement('base'); c.href = 'https://four.test/'; h.insertBefore(c, h.firstChild)"));
        Assert.Equal("https://three.test/", Base("h.moveBefore(h.lastChild, c)"));
        Assert.Equal(own, Base("h.textContent = ''"));
    }

    [Fact]
    public void Reading_the_title_between_other_changes_walks_the_tree_once_and_follows_the_title()
    {
        var env = new Env(MutableDocument.Parse("<html><head><title>one</title></head><body></body></html>"));
        Assert.Equal("one", Eval(env, "document.title"));
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal("one", Eval(env, "document.body.appendChild(document.createElement('div')); document.title"));
        }

        Assert.Equal(1, env.Page.DocumentObject!.TitleElements.Rebuilds);
        Assert.Equal("two", Eval(env, "document.querySelector('title').textContent = 'two'; document.title"));
        Assert.Equal("zero", Eval(env, "var t = document.createElement('title'); t.textContent = 'zero'; document.head.prepend(t); document.title"));
        Assert.Equal("two", Eval(env, "t.remove(); document.title"));
        Assert.Equal("", Eval(env, "document.head.remove(); document.title"));
    }
}
