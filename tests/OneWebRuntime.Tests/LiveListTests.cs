using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;
using ShadowRootMode = RecursiveAI.OneWebRuntime.Dom.ShadowRootMode;
using ShadowRootInit = RecursiveAI.OneWebRuntime.Dom.ShadowRootInit;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Document = RecursiveAI.OneWebRuntime.Dom.Document;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Live lists follow every change that can alter them, and walk the tree for no other.</summary>
public sealed class LiveListTests
{
    private const string Markup = """
        <!DOCTYPE html><body>
        <div id=a class="one"><p>text</p><p class="one two" name=n>more</p><a href=x>x</a><a name=y>y</a><img name=i><script type=x></script><embed></div>
        <form id=f><input name=q><fieldset><select><option>1<optgroup><option>2</optgroup></select></fieldset></form>
        <input form=f name=q2><div id=other><span></span></div>
        <table><thead><tr><td>1<th>2</thead><tbody><tr><td>3</tbody><tfoot><tr><td>4</tfoot></table>
        <map name=m><area href=z></map><datalist><option>d</datalist></body>
        """;

    [Theory]
    [InlineData(1, "")]
    [InlineData(2, "")]
    [InlineData(3, "")]
    [InlineData(4, "")]
    [InlineData(5, "<!DOCTYPE html>")]
    [InlineData(6, "<!DOCTYPE html>")]
    [InlineData(7, "<!DOCTYPE html>")]
    [InlineData(8, "<!DOCTYPE html>")]
    public void Every_list_equals_a_fresh_walk_after_random_changes(int seed, string doctype)
    {
        var env = new Env(MutableDocument.Parse(doctype + Markup.Replace("<!DOCTYPE html>", "", StringComparison.Ordinal)));
        var document = env.Page.DocumentObject!;
        var random = new Random(seed);
        var shadowRoot = document.GetElementById("other")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadowRoot.AppendChild(document.CreateElement("div"));
        var lists = Lists(document);

        for (int step = 0; step < 1500; step++)
        {
            string change = Mutate(document, random);
            // Most lists are read now and then, so that changes pile up for them; all of them at times.
            bool all = step % 40 == 39;
            foreach (var (name, actual, expected) in lists)
            {
                if (all || random.Next(4) == 0)
                {
                    var want = expected();
                    var got = actual();
                    Assert.True(want.SequenceEqual(got), $"seed {seed}, step {step} ({change}): {name}: {got.Count} members, a walk finds {want.Count}");
                }
            }

            CheckFormNames(document, random, $"seed {seed}, step {step} ({change})");
        }
    }

    private static readonly string[] Tags = ["div", "p", "span", "a", "img", "form", "input", "select", "option", "optgroup", "fieldset", "table", "thead", "tbody", "tfoot", "tr", "td", "th", "script", "embed", "area", "button", "object", "svg:a"];
    private static readonly string[] Attributes = ["class", "id", "name", "href", "form", "type", "style", "data-x", "title"];
    private static readonly string[] Values = ["", "one", "two", "one two", "f", "n", "q", "image", "text", "a"];

    private static List<MutableNode> Walk(MutableNode root, Func<MutableNode, bool> filter)
    {
        var found = new List<MutableNode>();
        for (var n = DomHost.NextInTree(root, root); !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind == NodeKind.Element && filter(n))
            {
                found.Add(n);
            }
        }
        return found;
    }

    private static List<MutableNode> Children(MutableNode parent, Func<MutableNode, bool>? filter = null)
    {
        var found = new List<MutableNode>();
        for (var c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (filter is null || (c.Kind == NodeKind.Element && filter(c)))
            {
                found.Add(c);
            }
        }
        return found;
    }

    private static List<MutableNode> Members(HTMLCollection list)
    {
        var found = new List<MutableNode>();
        for (uint i = 0; i < list.Length; i++)
        {
            found.Add(list.Item(i)!.MNode);
        }
        return found;
    }

    private static List<MutableNode> Members(NodeList list)
    {
        var found = new List<MutableNode>();
        for (uint i = 0; i < list.Length; i++)
        {
            found.Add(list.Item(i)!.MNode);
        }
        return found;
    }

    private static bool Html(MutableNode n, params string[] names) => n.Namespace == ElementNamespace.Html && names.Contains(n.LocalName);

    private static bool HasClass(MutableNode n, bool quirks, params string[] wanted)
    {
        var have = (n.GetAttribute("class") ?? "").Split(' ');
        return wanted.All(w => have.Contains(w, quirks ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal));
    }

    private static List<(string, Func<List<MutableNode>>, Func<List<MutableNode>>)> Lists(Document document)
    {
        var lists = new List<(string, Func<List<MutableNode>>, Func<List<MutableNode>>)>();
        MutableNode root = document.MNode;
        bool quirks = document.MNode.Document!.Mode == QuirksMode.Quirks;
        void Add(string name, HTMLCollection list, Func<List<MutableNode>> expected) => lists.Add((name, () => Members(list), expected));
        void Nodes(string name, NodeList list, Func<List<MutableNode>> expected) => lists.Add((name, () => Members(list), expected));

        var body = (Element)document.Body!;
        var div = document.GetElementById("a")!;
        var other = document.GetElementById("other")!;
        var form = (HTMLFormElement)document.GetElementById("f")!;
        var fieldset = (HTMLFieldSetElement)document.QuerySelector("fieldset")!;
        var select = (HTMLSelectElement)document.QuerySelector("select")!;
        var table = (HTMLTableElement)document.QuerySelector("table")!;
        var tbody = (HTMLTableSectionElement)document.QuerySelector("tbody")!;
        var row = (HTMLTableRowElement)document.QuerySelector("tr")!;
        var map = (HTMLMapElement)document.QuerySelector("map")!;
        var datalist = (HTMLDataListElement)document.QuerySelector("datalist")!;
        var detached = document.CreateElement("div");
        detached.InnerHTML = "<p class=one></p><div></div>";

        foreach (Element scope in new[] { body, div, other, detached })
        {
            var s = scope;
            Add("tag p", s.GetElementsByTagName("p"), () => Walk(s.MNode, e => e.LocalName == "p"));
            Add("tag *", s.GetElementsByTagName("*"), () => Walk(s.MNode, _ => true));
            Add("ns a", s.GetElementsByTagNameNS("http://www.w3.org/1999/xhtml", "a"), () => Walk(s.MNode, e => Html(e, "a")));
            Add("class one", s.GetElementsByClassName("one"), () => Walk(s.MNode, e => HasClass(e, quirks, "one")));
            Add("class two one", s.GetElementsByClassName("two one"), () => Walk(s.MNode, e => HasClass(e, quirks, "one", "two")));
            Add("children", s.Children, () => Children(s.MNode, _ => true));
            Nodes("childNodes", s.ChildNodes, () => Children(s.MNode));
        }

        Add("document tag input", document.GetElementsByTagName("INPUT"), () => Walk(root, e => Html(e, "input")));
        Nodes("by name q", document.GetElementsByName("q"), () => Walk(root, e => e.Namespace == ElementNamespace.Html && e.GetAttribute("name") == "q"));
        var html = (Document)document;
        Add("forms", html.Forms, () => Walk(root, e => Html(e, "form")));
        Add("images", html.Images, () => Walk(root, e => Html(e, "img")));
        Add("embeds", html.Embeds, () => Walk(root, e => Html(e, "embed")));
        Add("scripts", html.Scripts, () => Walk(root, e => Html(e, "script")));
        Add("links", html.Links, () => Walk(root, e => Html(e, "a", "area") && e.HasAttribute("href")));
        Add("anchors", html.Anchors, () => Walk(root, e => Html(e, "a") && e.HasAttribute("name")));
        Add("fieldset elements", fieldset.Elements, () => Walk(fieldset.MNode, e => Html(e, "button", "fieldset", "input", "object", "output", "select", "textarea")));
        Add("areas", map.Areas, () => Walk(map.MNode, e => e.LocalName == "area"));
        Add("datalist", datalist.Options, () => Walk(datalist.MNode, e => Html(e, "option")));
        Add("tbodies", table.TBodies, () => Children(table.MNode, e => Html(e, "tbody")));
        Add("table rows", table.Rows, () => TableParts.RowsOf(table.MNode).ToList());
        Add("tbody rows", tbody.Rows, () => Children(tbody.MNode, e => Html(e, "tr")));
        Add("cells", row.Cells, () => Children(row.MNode, e => Html(e, "td", "th")));
        Add("form elements", form.Elements, () => form.OwnedControls(includeImageButtons: false).Select(e => e.MNode).ToList());
        lists.Add(("options", () => select.OptionList().Select(e => e.MNode).ToList(), () => Walk(select.MNode, e => Html(e, "option")
            && (e.Parent == select.MNode || (Html(e.Parent, "optgroup") && e.Parent.Parent == select.MNode)))));
        // A shadow tree hanging on an element of the document, which changes of it must not leak into and out of which elements can move.
        var shadow = document.GetElementById("other")!.ShadowRoot!;
        lists.Add(("shadow children", () => Members(shadow.Children), () => Children(shadow.MNode, _ => true)));
        lists.Add(("shadow childNodes", () => Members(shadow.ChildNodes), () => Children(shadow.MNode)));
        return lists;
    }

    private static void CheckFormNames(Document document, Random random, string where)
    {
        if (document.QuerySelector("form") is not HTMLFormElement form)
        {
            return;
        }
        string name = Values[1 + random.Next(Values.Length - 1)];
        bool Named(MutableNode n) => n.GetAttribute("id") == name || n.GetAttribute("name") == name;
        var want = form.OwnedControls(includeImageButtons: false).Select(e => e.MNode).Where(Named).ToList();
        if (want.Count == 0)
        {
            want = Walk(form.MNode, e => Html(e, "img") && Named(e));
        }

        // With no match the answer comes from the past names.
        if (want.Count == 0)
        {
            return;
        }
        var got = form.FindNamed(name);
        Assert.True(got is not null, $"{where}: form[{name}] found nothing");
        if (want.Count == 1)
        {
            Assert.True(got!.Value.Is2 && got.Value.As2().MNode == want[0], $"{where}: form[{name}] is not the one match");
        }
        else
        {
            Assert.True(got!.Value.Is1 && (int)got.Value.As1().Length == want.Count, $"{where}: form[{name}] has the wrong count");
        }
    }

    private static string Mutate(Document document, Random random)
    {
        var root = document.DocumentElement!;
        var elements = Walk(document.MNode, _ => true);
        if (document.GetElementById("other")?.ShadowRoot is { } shadow)
        {
            elements.AddRange(Walk(shadow.MNode, _ => true));
        }
        Element Pick() => (Element)root.Ctx.Wrap(elements[random.Next(elements.Count)])!;
        // The elements the lists hang on are picked more often, and never removed.
        bool Fixed(Element e) => e == root || e == document.Body || e == document.Head;
        Element target = Pick();
        try
        {
            switch (random.Next(9))
            {
                case 0:
                {
                    string tag = Tags[random.Next(Tags.Length)];
                    var made = tag == "svg:a" ? document.CreateElementNS("http://www.w3.org/2000/svg", "a") : document.CreateElement(tag);
                    if (random.Next(2) == 0)
                    {
                        made.SetAttribute(Attributes[random.Next(6)], Values[random.Next(Values.Length)]);
                    }
                    target.InsertBefore(made, random.Next(2) == 0 ? target.FirstChild : null);
                    return "insert " + tag;
                }
                case 1:
                    if (!Fixed(target) && elements.Count > 20)
                    {
                        target.Remove();
                        return "remove";
                    }
                    return "none";
                case 2:
                {
                    var moved = Pick();
                    if (!Fixed(moved))
                    {
                        target.InsertBefore(moved, random.Next(2) == 0 ? target.FirstChild : null);
                    }
                    return "move " + moved.LocalName;
                }
                case 3:
                {
                    var moved = Pick();
                    if (!Fixed(moved))
                    {
                        target.MoveBefore(moved, target.FirstChild);
                    }
                    return "moveBefore " + moved.LocalName;
                }
                case 4:
                case 5:
                {
                    string attribute = Attributes[random.Next(Attributes.Length)];
                    if (random.Next(3) == 0)
                    {
                        target.RemoveAttribute(attribute);
                        return "remove attribute " + attribute;
                    }
                    target.SetAttribute(attribute, Values[random.Next(Values.Length)]);
                    return "set " + attribute + " on " + target.LocalName;
                }
                case 6:
                    target.AppendChild(document.CreateTextNode("t"));
                    return "text";
                case 7:
                    if (!Fixed(target) && random.Next(3) == 0)
                    {
                        // Out of the tree, changed there, and back.
                        var parent = target.ParentNode!;
                        target.Remove();
                        target.SetAttribute("id", Values[random.Next(Values.Length)]);
                        parent.AppendChild(target);
                        return "take out and put back " + target.LocalName;
                    }
                    var away = new Env(MutableDocument.Parse("<body>")).Page.DocumentObject!;
                    if (!Fixed(target) && elements.Count > 40)
                    {
                        away.Body!.AppendChild(away.AdoptNode(target));
                        return "adopt " + target.LocalName;
                    }
                    return "none";
                default:
                    if (!Fixed(target))
                    {
                        target.InnerHTML = "<span class=one name=q></span><input name=q id=f><tr></tr>";
                        return "innerHTML of " + target.LocalName;
                    }
                    return "none";
            }
        }
        catch (DomException)
        {
            // A move into itself, or an insertion the tree does not allow.
            return "refused";
        }
    }

    [Fact]
    public void Unrelated_changes_walk_nothing()
    {
        var env = new Env(MutableDocument.Parse(Markup));
        var document = (Document)env.Page.DocumentObject!;
        var div = document.GetElementById("a")!;
        var other = document.GetElementById("other")!;
        var span = document.QuerySelector("span")!;
        var form = (HTMLFormElement)document.GetElementById("f")!;
        var select = (HTMLSelectElement)document.QuerySelector("select")!;
        var table = (HTMLTableElement)document.QuerySelector("table")!;

        var byTag = (LiveHtmlCollection)document.GetElementsByTagName("p");
        var byClass = (LiveHtmlCollection)document.GetElementsByClassName("two");
        var scoped = (LiveHtmlCollection)div.GetElementsByTagName("span");
        var children = (LiveHtmlCollection)div.Children;
        var childNodes = (LiveNodeList)div.ChildNodes;
        var forms = (LiveHtmlCollection)document.Forms;
        var links = (LiveHtmlCollection)document.Links;
        var rows = (LiveHtmlCollection)table.Rows;
        var controls = (FormControlsCollection)form.Elements;
        var options = select.OptionNodes;

        Func<string> read = () => string.Join(' ', byTag.Length, byClass.Length, scoped.Length, children.Length, childNodes.Length, forms.Length, links.Length, rows.Length, controls.Length, select.Length);
        Func<string> walks = () => string.Join(' ', byTag.Walks, byClass.Walks, scoped.Walks, children.Walks, childNodes.Walks, forms.Walks, links.Walks, rows.Walks, controls.Walks, options.Walks);
        const string Once = "1 1 1 1 1 1 1 1 1 1";
        string first = read();
        Assert.Equal(Once, walks());
        Assert.Null(form.FindNamed("nothing"));
        Assert.NotNull(form.FindNamed("q"));
        int searches = form.NameSearches;

        for (int i = 0; i < 20; i++)
        {
            span.TextContent = "n" + i;
            span.SetAttribute("style", "width: " + i + "px");
            span.SetAttribute("data-x", "" + i);
            span.SetAttribute("class", "c" + i);
            other.AppendChild(document.CreateElement("div"));
            other.LastElementChild!.Remove();
            Assert.Equal(first, read());
            Assert.NotNull(form.FindNamed("q"));
        }

        Assert.Equal(Once, walks());
        Assert.Equal(searches, form.NameSearches);

        // And each is made again after a change that concerns it.
        div.AppendChild(document.CreateElement("p"));
        Assert.Equal(3u, byTag.Length);
        Assert.Equal(1u, byClass.Length);
        other.SetAttribute("class", "two");
        Assert.Equal(2u, byClass.Length);
        span.SetAttribute("name", "q");
        Assert.Equal(2u, links.Length);
        other.SetAttribute("href", "x");
        Assert.Equal(2u, links.Length);
        document.QuerySelector("[name=y]")!.SetAttribute("href", "y");
        Assert.Equal(3u, links.Length);
        read();
        Assert.Equal("2 2 1 2 2 1 2 1 1 1", walks());
    }

    [Fact]
    public void The_form_id_an_element_takes_away_is_noticed()
    {
        var env = new Env(MutableDocument.Parse("<!DOCTYPE html><body><p></p><form id=f></form><input form=f>"));
        var document = env.Page.DocumentObject!;
        var form = (HTMLFormElement)document.QuerySelector("form")!;
        Assert.Equal(1u, form.Elements.Length);
        document.QuerySelector("p")!.SetAttribute("id", "f");
        Assert.Equal(0u, form.Elements.Length);
        document.QuerySelector("p")!.Remove();
        Assert.Equal(1u, form.Elements.Length);
    }

    [Fact]
    public void A_custom_element_becoming_listed_is_noticed()
    {
        var env = new Env(MutableDocument.Parse("<!DOCTYPE html><body><form><fieldset><x-field name=c></x-field></fieldset></form>"));
        var document = env.Page.DocumentObject!;
        var form = (HTMLFormElement)document.QuerySelector("form")!;
        var fieldset = (HTMLFieldSetElement)document.QuerySelector("fieldset")!;
        Assert.Equal((1u, 0u), (form.Elements.Length, fieldset.Elements.Length));
        env.Page.Engine.Evaluate("customElements.define('x-field', class extends HTMLElement { static formAssociated = true; })");
        Assert.Equal((2u, 1u), (form.Elements.Length, fieldset.Elements.Length));
    }

    [Fact]
    public void A_declarative_shadow_root_that_is_taken_over_is_seen_empty()
    {
        var env = new Env(MutableDocument.Parse("<!DOCTYPE html><body><div><template shadowrootmode=open><p></p></template></div>"));
        var host = env.Page.DocumentObject!.QuerySelector("div")!;
        var children = host.ShadowRoot!.ChildNodes;
        Assert.Equal(1u, children.Length);
        host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        Assert.Equal(0u, children.Length);
    }
}
