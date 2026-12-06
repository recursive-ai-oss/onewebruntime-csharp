using System.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The named properties of <c>document</c> (HTML §7.2.4.1) and the table behind them.</summary>
public sealed class DocumentNamedPropertyTests
{
    private static string Eval(Env env, string source) => env.Page.Engine.ToDisplayString(env.Page.Engine.Evaluate(source));

    private static Env Page(string body) => new(MutableDocument.Parse("<html><body>" + body + "</body></html>"));

    [Fact]
    public void A_named_form_is_a_property_of_the_document_and_several_make_a_live_collection()
    {
        var env = Page("<form name=foo id=f1></form><div id=plain></div>");
        Assert.Equal("true", Eval(env, "document.foo === document.getElementById('f1')"));
        Assert.Equal("undefined", Eval(env, "String(document.plain)"));
        Assert.Equal("undefined", Eval(env, "String(document.f1)"));

        // HTML §7.2.4.1: more than one element gives an HTMLCollection of them, in tree order, and it is live.
        Eval(env, "var second = document.createElement('img'); second.setAttribute('name', 'foo'); document.body.append(second);");
        Assert.Equal("HTMLCollection 2 FORM IMG", Eval(env, "var c = document.foo; c.constructor.name + ' ' + c.length + ' ' + c[0].tagName + ' ' + c[1].tagName"));
        Eval(env, "second.remove();");
        Assert.Equal("true", Eval(env, "document.foo === document.getElementById('f1')"));
        Assert.Equal("1", Eval(env, "c.length"));
    }

    [Fact]
    public void Only_embed_form_iframe_img_and_object_are_exposed_and_ids_count_for_object_and_named_img()
    {
        var env = Page("<object id=o></object><img id=i1><img id=i2 name=n2><embed id=e><embed name=en><form id=fid><iframe name=fr></iframe><div name=dn></div>");
        Assert.Equal("OBJECT", Eval(env, "document.o.tagName"));
        Assert.Equal("undefined", Eval(env, "String(document.i1)"));
        Assert.Equal("IMG IMG", Eval(env, "document.i2.tagName + ' ' + document.n2.tagName"));
        Assert.Equal("undefined", Eval(env, "String(document.e)"));
        Assert.Equal("EMBED", Eval(env, "document.en.tagName"));
        Assert.Equal("undefined", Eval(env, "String(document.fid)"));
        Assert.Equal("IFRAME", Eval(env, "document.fr.tagName"));
        Assert.Equal("undefined", Eval(env, "String(document.dn)"));
        Assert.Equal(["o", "n2", "i2", "en", "fr"], env.Page.DocumentObject!.SupportedPropertyNames);
    }

    [Fact]
    public void A_named_element_shadows_the_documents_own_members_until_it_goes()
    {
        // Document is [LegacyOverrideBuiltIns]: the named property wins over a built-in of the same name.
        var env = Page("<form name=title></form><img name=createElement>");
        Assert.Equal("FORM", Eval(env, "document.title.tagName"));
        Assert.Equal("IMG", Eval(env, "document.createElement.tagName"));
        Eval(env, "document.querySelector('form').remove(); document.querySelector('img').remove();");
        Assert.Equal("string function", Eval(env, "typeof document.title + ' ' + typeof document.createElement"));
    }

    [Fact]
    public void Every_way_of_changing_the_tree_or_the_attributes_reaches_the_table()
    {
        var env = Page("<p id=host></p>");
        Assert.Equal("undefined", Eval(env, "String(document.a)"));

        Eval(env, "document.getElementById('host').innerHTML = '<form name=a></form>';");
        Assert.Equal("FORM", Eval(env, "document.a.tagName"));

        Eval(env, "document.a.setAttribute('name', 'b');");
        Assert.Equal("undefined FORM", Eval(env, "String(document.a) + ' ' + document.b.tagName"));

        Eval(env, "document.b.removeAttribute('name');");
        Assert.Equal("undefined", Eval(env, "String(document.b)"));

        // A subtree that holds the element goes in and out as a whole.
        Eval(env, "var wrap = document.createElement('div'); wrap.innerHTML = '<section><img name=deep id=x></section>'; document.body.append(wrap);");
        Assert.Equal("IMG IMG", Eval(env, "document.deep.tagName + ' ' + document.x.tagName"));
        Eval(env, "wrap.remove();");
        Assert.Equal("undefined", Eval(env, "String(document.deep)"));
        Eval(env, "document.body.append(wrap);");
        Assert.Equal("IMG", Eval(env, "document.deep.tagName"));
        Eval(env, "document.body.textContent = '';");
        Assert.Equal("undefined", Eval(env, "String(document.deep)"));

        // An id counts for an img only while it has a name.
        Eval(env, "document.body.innerHTML = '<img id=late>'; document.body.firstChild.setAttribute('name', 'n');");
        Assert.Equal("IMG IMG", Eval(env, "document.late.tagName + ' ' + document.n.tagName"));
        Eval(env, "document.body.outerHTML = '<body><object id=viaOuter></object></body>';");
        Assert.Equal("OBJECT undefined", Eval(env, "document.viaOuter.tagName + ' ' + String(document.late)"));
    }

    [Fact]
    public void Reads_do_not_walk_the_tree_and_a_change_to_other_elements_costs_nothing()
    {
        var sb = new StringBuilder("<form name=target></form>");
        for (int i = 0; sb.Length < 200_000; i++)
        {
            sb.Append("<div class=row id=r").Append(i).Append("><span>text ").Append(i).Append("</span></div>");
        }

        var env = Page(sb.ToString());
        var document = env.Page.DocumentObject!;
        Assert.Equal("FORM", Eval(env, "document.target.tagName"));
        Assert.Equal(1, document.NamedElements.Rebuilds);

        // Thousands of reads of members and of the named property, and edits that touch no exposed element, never rebuild.
        Eval(env, "for (let i = 0; i < 5000; i++) { document.nodeType; document.title; document.target; const d = document.createElement('div'); document.body.appendChild(d); d.setAttribute('name', 'x' + i); d.id = 'y' + i; d.remove(); }");
        Assert.Equal(1, document.NamedElements.Rebuilds);

        // An exposed element changing marks the table stale once, however many reads follow.
        Eval(env, "document.body.append(document.createElement('form'));");
        Eval(env, "for (let i = 0; i < 5000; i++) { document.target; document.nodeType; }");
        Assert.Equal(2, document.NamedElements.Rebuilds);
    }
}
