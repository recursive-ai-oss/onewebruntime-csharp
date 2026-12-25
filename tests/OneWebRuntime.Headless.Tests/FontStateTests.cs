using System;
using System.Linq;
using OneRender.Fonts;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A host that fetches font files itself says where the faces stand.
public sealed class FontStateTests
{
    [Fact]
    public void A_face_the_host_is_still_fetching_is_loading_until_the_host_says_otherwise()
    {
        using HeadlessPage page = Pages.Open("<style>@font-face{font-family:X;src:url(x.ttf)} p{font:20px X}</style><p>a</p>"
            + "<script>const note = () => console.log(document.fonts.status, [...document.fonts][0].status, document.fonts.check('20px X'));"
            + "document.fonts.onloadingerror = () => console.log('error'); document.fonts.onloadingdone = () => console.log('done');</script>");
        FontLoadState? state = FontLoadState.Loading;
        page.Layout.FontSourceState = sources => sources.SequenceEqual(["x.ttf"]) ? state : null;
        void Note() => page.RunOnLoop(() => page.Script.Engine.Evaluate("note()"));
        Note();
        state = FontLoadState.Loaded;
        page.RunOnLoop(page.Script.UpdateFontFaces);
        Note();
        // A face that was asked for does not go back.
        state = FontLoadState.Unloaded;
        Note();

        Assert.Equal("loading loading false,done,loaded loaded true,loaded loaded true", string.Join(",", page.Console.Select(m => m.Text)));
    }

    // Loading a face of a page rule brings the list of faces up to date while load() goes through it.
    [Fact]
    public void Loading_two_faces_of_a_family_that_fail_rejects_with_NetworkError()
    {
        using HeadlessPage page = Pages.Open("<style>@font-face{font-family:X;src:url(a.woff2)}@font-face{font-family:X;font-weight:700;src:url(b.woff2)}</style><p>a</p>"
            + "<script>document.fonts.load('20px X').then(f => console.log('resolved ' + f.length), e => console.log(e.name));</script>");
        page.RunUntilIdle();
        Assert.Equal("NetworkError", string.Join(",", page.Console.Select(m => m.Text)));
    }

    // An iframe whose document has nothing in it yet (one that is on its way, or that a script has opened) is drawn as an empty page.
    [Fact]
    public void Painting_a_frame_with_nothing_in_it_keeps_the_page_its_font_faces()
    {
        byte[] mono = DefaultFonts.Faces.First(f => f.Family.Contains("Mono", StringComparison.Ordinal)).ReadAllBytes();
        using HeadlessPage page = Pages.Open(new MapResolver().AddBytes("/mono.ttf", mono, "font/ttf"), "<style>@font-face{font-family:X;src:url(mono.ttf)} span{font:40px X,serif}</style>"
            + "<span id=i>iiiiiiiiii</span><br><span id=m>mmmmmmmmmm</span><br>");
        string Eval(string script) => page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));
        page.RunUntilIdle();
        const string State = "document.fonts.size + ' ' + (i.offsetWidth === m.offsetWidth)";
        Assert.Equal("1 true", Eval(State));

        Eval("const f = document.body.appendChild(document.createElement('iframe')); f.contentDocument.documentElement.remove()");
        page.Capture();
        Eval("document.body.insertAdjacentHTML('beforeend', '<br><span id=j>iiiiiiiiii</span><br><span id=n>mmmmmmmmmm</span>')");

        Assert.Equal("1 true", Eval(State));
        Assert.Equal("true", Eval("j.offsetWidth === n.offsetWidth && j.offsetWidth === i.offsetWidth"));
    }
}
