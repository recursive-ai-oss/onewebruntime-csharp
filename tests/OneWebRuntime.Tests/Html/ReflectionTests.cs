using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.HtmlBehaviour;

public sealed class ReflectionTests
{
    private static (Document, T) One<T>(string tag, string attrs = "")
        where T : Element
    {
        var (d, _, _) = HtmlFixture.Make($"<{tag} id=x {attrs}></{tag}>");
        return (d, d.Get<T>("x"));
    }

    [Fact]
    public void Strings_reflect_the_attribute_and_default_to_empty()
    {
        var (_, a) = One<HTMLAnchorElement>("a");
        Assert.Equal(string.Empty, a.Download);
        a.Download = "f.txt";
        Assert.Equal("f.txt", a.GetAttribute("download"));
        a.Hreflang = "fr";
        Assert.Equal("fr", a.GetAttribute("hreflang"));
    }

    [Fact]
    public void Urls_resolve_against_the_document_base_and_fall_back_to_the_text()
    {
        var (d, _, _) = HtmlFixture.Make("<img id=i src='pic.png'><img id=j src='http://[bad'>", head: "<base href='http://example.com/dir/'>");
        Assert.Equal("http://example.com/dir/pic.png", d.Get<HTMLImageElement>("i").Src);
        Assert.Equal("http://[bad", d.Get<HTMLImageElement>("j").Src);
        d.Get<HTMLImageElement>("i").RemoveAttribute("src");
        Assert.Equal(string.Empty, d.Get<HTMLImageElement>("i").Src);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("LTR", "ltr")]
    [InlineData("rtl", "rtl")]
    [InlineData("sideways", "")]
    public void Enumerated_attributes_return_the_canonical_keyword_or_the_default(string? attr, string expected)
    {
        var (_, e) = One<HTMLElement>("div", attr is null ? "" : $"dir='{attr}'");
        Assert.Equal(expected, e.Dir);
    }

    [Fact]
    public void Enumerated_missing_and_invalid_defaults_differ()
    {
        var (_, img) = One<HTMLImageElement>("img");
        Assert.Equal("auto", img.Decoding);
        Assert.Null(img.CrossOrigin);
        img.SetAttribute("crossorigin", "bogus");
        Assert.Equal("anonymous", img.CrossOrigin);
        img.SetAttribute("crossorigin", "USE-CREDENTIALS");
        Assert.Equal("use-credentials", img.CrossOrigin);
        img.CrossOrigin = null;
        Assert.False(img.HasAttribute("crossorigin"));
    }

    [Fact]
    public void Booleans_follow_presence()
    {
        var (_, b) = One<HTMLButtonElement>("button");
        Assert.False(b.Disabled);
        b.Disabled = true;
        Assert.Equal(string.Empty, b.GetAttribute("disabled"));
        b.Disabled = false;
        Assert.False(b.HasAttribute("disabled"));
    }

    [Fact]
    public void Integers_unsigned_non_negative_and_with_fallback()
    {
        var (_, input) = One<HTMLInputElement>("input", "size=' 12abc' maxlength=-5");
        Assert.Equal(12u, input.Size);
        Assert.Equal(-1, input.MaxLength);
        input.Size = uint.MaxValue;
        Assert.Equal("20", input.GetAttribute("size"));
        Assert.Equal("IndexSizeError", ((Action)(() => input.MaxLength = -3)).Name());
        input.MaxLength = 7;
        Assert.Equal(7, input.MaxLength);

        var (_, ta) = One<HTMLTextAreaElement>("textarea");
        Assert.Equal(20u, ta.Cols);
        Assert.Equal(2u, ta.Rows);
        Assert.Equal("IndexSizeError", ((Action)(() => ta.Cols = 0)).Name());
        ta.SetAttribute("cols", "0");
        Assert.Equal(20u, ta.Cols);
    }

    [Fact]
    public void Clamped_integers_clamp_when_read_and_written()
    {
        var (d, _, _) = HtmlFixture.Make("<table><tr><td id=x colspan=5000></td></tr></table>");
        var td = d.Get<HTMLTableCellElement>("x");
        Assert.Equal(1000u, td.ColSpan);
        // The clamp applies when reading; the setter writes the value as given.
        td.ColSpan = 0;
        Assert.Equal("0", td.GetAttribute("colspan"));
        Assert.Equal(1u, td.ColSpan);
        td.SetAttribute("colspan", "x");
        Assert.Equal(1u, td.ColSpan);
    }

    [Fact]
    public void Doubles_and_positive_doubles()
    {
        var (_, p) = One<HTMLProgressElement>("progress");
        Assert.Equal(1.0, p.Max);
        p.Max = 2.5;
        Assert.Equal("2.5", p.GetAttribute("max"));
        // HTML §2.6.1: a limited double ignores a setter value that is not greater than zero (no exception).
        p.Max = 0;
        Assert.Equal("2.5", p.GetAttribute("max"));
        p.SetAttribute("max", "-3");
        Assert.Equal(1.0, p.Max);
    }

    [Fact]
    public void Token_lists_are_the_same_object_and_live()
    {
        var (_, a) = One<HTMLAnchorElement>("a", "rel='noopener noreferrer'");
        Assert.Same(a.RelList, a.RelList);
        Assert.Equal(2u, a.RelList.Length);
        a.RelList.Add("nofollow");
        Assert.Equal("noopener noreferrer nofollow", a.Rel);
    }

    [Fact]
    public void Element_references_resolve_by_id_and_by_explicit_set()
    {
        var (d, _, _) = HtmlFixture.Make("<button id=b popovertarget=pop></button><div id=pop popover></div><div id=other popover></div>");
        var b = d.Get<HTMLButtonElement>("b");
        Assert.Same(d.GetElementById("pop"), b.PopoverTargetElement);
        b.PopoverTargetElement = d.GetElementById("other");
        Assert.Same(d.GetElementById("other"), b.PopoverTargetElement);
        Assert.Equal(string.Empty, b.GetAttribute("popovertarget"));
        b.PopoverTargetElement = null;
        Assert.False(b.HasAttribute("popovertarget"));
    }

    [Fact]
    public void Anchor_url_decomposition_reads_and_writes()
    {
        var (_, a) = One<HTMLAnchorElement>("a", "href='https://user:pw@example.com:8080/a/b?q=1#frag'");
        Assert.Equal("https:", a.Protocol);
        Assert.Equal("user", a.Username);
        Assert.Equal("pw", a.Password);
        Assert.Equal("example.com:8080", a.Host);
        Assert.Equal("example.com", a.Hostname);
        Assert.Equal("8080", a.Port);
        Assert.Equal("/a/b", a.Pathname);
        Assert.Equal("?q=1", a.Search);
        Assert.Equal("#frag", a.Hash);
        Assert.Equal("https://example.com:8080", a.Origin);
        a.Pathname = "/c";
        a.Search = "z=2";
        a.Hash = "";
        a.Port = "443";
        Assert.Equal("https://user:pw@example.com/c?z=2", a.Href);
    }

    [Fact]
    public void Template_content_and_hidden_union()
    {
        var (d, _, _) = HtmlFixture.Make("<template id=t><p>x</p></template><div id=h hidden=until-found></div>");
        Assert.NotNull(d.Get<HTMLTemplateElement>("t").Content.FirstChild);
        var h = d.Get<HTMLElement>("h");
        Assert.Equal("until-found", h.Hidden!.Value.As3());
        h.Hidden = new Union<bool, double, string>(false);
        Assert.False(h.HasAttribute("hidden"));
        h.Hidden = new Union<bool, double, string>(1.0);
        Assert.True(h.Hidden!.Value.As1());
    }

    [Fact]
    public void Html_element_members_with_rules()
    {
        var (d, _, _) = HtmlFixture.Make("<div id=a translate=no><span id=b></span></div><p id=c tabindex=' 3'>t</p><button id=d></button><div id=e contenteditable><i id=f></i></div>");
        Assert.False(d.Get<HTMLElement>("b").Translate);
        Assert.Equal(3, d.Get<HTMLElement>("c").TabIndex);
        Assert.Equal(0, d.Get<HTMLElement>("d").TabIndex);
        Assert.Equal(-1, d.Get<HTMLElement>("a").TabIndex);
        Assert.True(d.Get<HTMLElement>("f").IsContentEditable);
        Assert.Equal("true", d.Get<HTMLElement>("e").ContentEditable);
        Assert.Equal("inherit", d.Get<HTMLElement>("f").ContentEditable);
        Assert.Equal("SyntaxError", ((Action)(() => d.Get<HTMLElement>("f").ContentEditable = "maybe")).Name());
        var c = d.Get<HTMLElement>("c");
        c.InnerText = "a\nb";
        Assert.Equal("a<br>b", c.InnerHTML);
        Assert.Equal("a\nb", c.InnerText);
    }
}
