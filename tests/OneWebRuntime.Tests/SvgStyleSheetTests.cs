using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// The sheet of a style element in SVG (SVG 2 §6.2, CSSOM §6.3 LinkStyle), with the answers Chrome 156 gives.
public sealed class SvgStyleSheetTests
{
    private const string Helpers = "const ns = 'http://www.w3.org/2000/svg';"
        + "const S = e => e.sheet ? 'rules=' + e.sheet.cssRules.length : 'null';"
        + "const N = () => 'n=' + document.styleSheets.length + ' ' + getComputedStyle(document.querySelector('rect')).fill;";

    private static Env Open(string body)
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><body>" + body));
        env.Script(Helpers);
        return env;
    }

    [Fact]
    public void A_parsed_svg_style_has_a_sheet()
    {
        Env env = Open("<svg><defs><style id=p>rect{fill:red}</style></defs><rect/></svg>");
        env.Script("log(S(p), N())");
        Assert.Equal(["rules=1 n=1 rgb(255, 0, 0)"], env.Log);
    }

    [Fact]
    public void A_sheet_of_a_script_made_svg_style_follows_the_element()
    {
        Env env = Open("<svg><rect/></svg><div id=h></div>");
        env.Script("log(N()); const s = document.createElementNS(ns, 'style'); log(S(s)); document.querySelector('svg').appendChild(s); log(S(s), N());"
            + "s.textContent = 'rect{fill:blue}'; log(S(s), N()); s.textContent = 'rect{fill:green}a{}'; log(S(s), N());"
            + "s.media = 'print'; log(S(s), N(), s.sheet.media.mediaText); s.media = ''; s.disabled = true; log(S(s), N(), s.disabled);"
            + "s.disabled = false; s.type = 'text/plain'; log(S(s), N()); s.type = ''; log(S(s), N()); s.remove(); log(S(s), N());"
            + "h.innerHTML = '<svg><style>rect{fill:yellow}</style></svg>'; log(S(h.querySelector('style')), N());");
        Assert.Equal(
            [
                "n=0 rgb(0, 0, 0)", "null", "rules=0 n=1 rgb(0, 0, 0)", "rules=1 n=1 rgb(0, 0, 255)", "rules=2 n=1 rgb(0, 128, 0)",
                "rules=2 n=1 rgb(0, 0, 0) print", "rules=2 n=1 rgb(0, 0, 0) true", "null n=0 rgb(0, 0, 0)", "rules=2 n=1 rgb(0, 128, 0)",
                "null n=0 rgb(0, 0, 0)", "rules=1 n=1 rgb(255, 255, 0)",
            ],
            env.Log);
    }

    [Fact]
    public void Svg_styles_in_a_shadow_tree_and_built_out_of_the_document_have_sheets()
    {
        Env env = Open("<svg><rect/></svg><div id=h></div>");
        env.Script("log(N()); const sh = h.attachShadow({ mode: 'open' }); sh.innerHTML = '<svg><style>rect{}</style></svg>'; log(S(sh.querySelector('style')), sh.styleSheets.length);"
            + "const x = document.createElementNS(ns, 'svg'), y = document.createElementNS(ns, 'style'); y.append('b{}'); x.append(y); document.body.append(x); log(S(y), N());");
        Assert.Equal(["n=0 rgb(0, 0, 0)", "rules=1 1", "rules=1 n=1 rgb(0, 0, 0)"], env.Log);
    }
}
