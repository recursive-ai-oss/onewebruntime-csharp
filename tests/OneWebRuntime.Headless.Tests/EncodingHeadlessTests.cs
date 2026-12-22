using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>A document's bytes are decoded as HTML says (byte order mark, Content-Type charset, meta, windows-1252), on load and on navigation.</summary>
public sealed class EncodingHeadlessTests
{
    private const string Read = "document.characterSet + ' ' + document.getElementById('t').textContent";

    private static string Eval(HeadlessPage page, string script) =>
        page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(script)));

    // Latin-1 turns each character below U+0100 into the byte of that value, which is how the bytes of each case are written.
    private static byte[] Bytes(string latin1) => System.Text.Encoding.Latin1.GetBytes(latin1);

    [Theory]
    [InlineData("text/html; charset=windows-1251", "<p id=t>\u00ef\u00f0\u00e8</p>", "windows-1251 при")]
    [InlineData("text/html", "<meta charset=shift_jis><p id=t>\u0093\u00fa\u0096\u007b</p>", "Shift_JIS 日本")]
    [InlineData("text/html", "<meta http-equiv=content-type content='text/html; charset=utf-8'><p id=t>\u00c3\u00a9</p>", "UTF-8 é")]
    [InlineData("text/html; charset=windows-1251", "\u00ef\u00bb\u00bf<p id=t>\u00c3\u00a9</p>", "UTF-8 é")]
    [InlineData("text/html", "<p id=t>\u00e9\u0093</p>", "windows-1252 é“")]
    [InlineData("application/xhtml+xml", "<?xml version='1.0' encoding='windows-1251'?><p xmlns='http://www.w3.org/1999/xhtml' id='t'>\u00ef</p>", "windows-1251 п")]
    public void The_first_document_and_a_navigation_decode_alike(string type, string body, string expected)
    {
        var files = new MapResolver().AddBytes("/a.html", Bytes(body), type);
        using HeadlessPage first = HeadlessPage.Load(new Uri(Pages.Root, "a.html"), new HeadlessOptions { Resolver = files });
        Assert.Equal(expected, Eval(first, Read));

        using HeadlessPage navigated = Pages.Open(files, "<p>start</p>");
        Eval(navigated, "location.href = '/a.html'");
        navigated.RunUntilIdle();
        Assert.Equal(expected, Eval(navigated, Read));
    }

    [Fact]
    public void A_refresh_header_is_followed_from_the_first_document_and_from_a_navigation()
    {
        var files = new MapResolver().Add("/b.html", "<p id=t>b</p>");
        var headers = new WithRefresh(files);
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "r.html"), new HeadlessOptions { Resolver = headers });
        page.RunUntilIdle(5_000);
        Assert.Equal("/b.html", page.Url.AbsolutePath);
        Eval(page, "location.href = '/r.html'");
        page.RunUntilIdle(5_000);
        Assert.Equal("/b.html", page.Url.AbsolutePath);
    }

    private sealed class WithRefresh(MapResolver inner) : RecursiveAI.OneWebRuntime.Host.IResourceResolver
    {
        public System.Threading.Tasks.ValueTask<RecursiveAI.OneWebRuntime.Host.ResourceResponse> FetchAsync(RecursiveAI.OneWebRuntime.Host.ResourceRequest request, System.Threading.CancellationToken cancellationToken) =>
            request.Url.AbsolutePath == "/r.html"
                ? new(new RecursiveAI.OneWebRuntime.Host.ResourceResponse(200) { FinalUrl = request.Url, Headers = [new("Content-Type", "text/html"), new("Refresh", "1; url=b.html")] })
                : inner.FetchAsync(request, cancellationToken);

        public System.Threading.Tasks.ValueTask<RecursiveAI.OneWebRuntime.Host.IWebSocketChannel> ConnectWebSocketAsync(Uri url, System.Collections.Generic.IReadOnlyList<string> protocols, string? initiatorOrigin, System.Threading.CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
    }

    [Fact]
    public void A_declaration_after_the_first_kilobyte_is_found()
    {
        var files = new MapResolver().AddBytes("/a.html", Bytes("<!--" + new string('x', 3000) + "--><meta charset=windows-1251><p id=t>\u00ef</p>"), "text/html");
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "a.html"), new HeadlessOptions { Resolver = files });
        Assert.Equal("windows-1251 п", Eval(page, Read));
    }

    [Fact]
    public void A_text_document_and_a_classic_script_follow_their_charsets()
    {
        var files = new MapResolver()
            .AddBytes("/a.txt", Bytes("\u00ef"), "text/plain; charset=windows-1251")
            .AddBytes("/own.js", Bytes("window.own = '\u00ef'"), "text/javascript; charset=windows-1251")
            .AddBytes("/attribute.js", Bytes("window.attribute = '\u00ef'"), "text/javascript")
            .AddBytes("/page.js", Bytes("window.page = '\u00e9'"), "text/javascript");
        using HeadlessPage page = Pages.Open(files, "<meta charset=windows-1252><script src=own.js></script><script src=attribute.js charset=windows-1251></script><script src=page.js></script>");
        Assert.Equal("п п é", Eval(page, "[own, attribute, page].join(' ')"));
        Eval(page, "location.href = '/a.txt'");
        page.RunUntilIdle();
        Assert.Equal("windows-1251 п", Eval(page, "document.characterSet + ' ' + document.querySelector('pre').textContent"));
    }

    // CSS Syntax: byte order mark, Content-Type, @charset, then the encoding of the document or sheet that refers to it.
    [Theory]
    [InlineData("text/css", "", "sjis")]
    [InlineData("text/css; charset=euc-jp", "@charset \"utf-8\";", "eucjp")]
    [InlineData("text/css", "@charset \"euc-jp\";", "eucjp")]
    [InlineData("text/css; charset=euc-jp", "bom", "utf8")]
    [InlineData("text/css", "import", "eucjp")]
    public void A_style_sheet_is_decoded_by_its_bom_type_charset_rule_and_referrer(string type, string prefix, string encoded)
    {
        byte[] word = encoded switch { "sjis" => [0x93, 0xFA], "eucjp" => [0xC6, 0xFC], _ => [0xE6, 0x97, 0xA5] };
        byte[] sheet = [.. prefix == "bom" ? [0xEF, 0xBB, 0xBF] : System.Text.Encoding.ASCII.GetBytes(prefix == "import" ? "" : prefix),
            .. "p{font-family:'"u8, .. word, .. "'}"u8];
        var files = new MapResolver();
        if (prefix == "import")
        {
            // The imported sheet says nothing: it takes the encoding of the sheet that imports it, not the document's.
            files.AddBytes("/a.css", System.Text.Encoding.ASCII.GetBytes("@charset \"euc-jp\";@import 'b.css';"), type).AddBytes("/b.css", sheet, type);
        }
        else
        {
            files.AddBytes("/a.css", sheet, type);
        }

        using HeadlessPage page = Pages.Open(files, "<meta charset=shift_jis><link rel=stylesheet href=a.css><p>x</p>");
        page.RunUntilIdle();
        const string Rule = "let s = document.styleSheets[0]; while (s.cssRules[0].styleSheet) s = s.cssRules[0].styleSheet; ";
        Assert.Equal("\u65e5 \u65e5", page.RunOnLoop(() => page.Script.Engine.ToDisplayString(page.Script.Engine.Evaluate(
            Rule + "[s.cssRules[s.cssRules.length - 1].style.fontFamily, getComputedStyle(document.querySelector('p')).fontFamily].map(f => f.replaceAll('\"', '')).join(' ')"))));
    }
}
