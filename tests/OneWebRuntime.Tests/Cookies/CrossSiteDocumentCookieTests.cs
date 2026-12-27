using System;
using System.Linq;
using RecursiveAI.OneWebRuntime.Cookies;
using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests.Cookies;

/// <summary><c>document.cookie</c> of a frame of another site: <c>SameSite=None</c> cookies only (RFC 6265bis §5.7 and §5.8.3).</summary>
public sealed class CrossSiteDocumentCookieTests
{
    [Theory]
    [InlineData(ThirdPartyCookiePolicy.Allow, false)]
    [InlineData(ThirdPartyCookiePolicy.Block, true)]
    public void A_cross_site_frame_reads_and_stores_SameSite_None_cookies_only(ThirdPartyCookiePolicy policy, bool partitioned)
    {
        var jar = new CookieJar(new CookieJarOptions { ThirdParty = policy });
        var r = new Rig(cookies: jar).Page("https://other.test/f", "<p>f</p>").Start("<iframe src=https://other.test/f></iframe>");
        foreach ((string name, CookieSameSite sameSite) in new[] { ("strict", CookieSameSite.Strict), ("lax", CookieSameSite.Lax),
            ("unmarked", CookieSameSite.Unspecified), ("none", CookieSameSite.None) })
        {
            jar.Add(new Cookie(name, "1", "other.test") { Secure = true, SameSite = sameSite, PartitionKey = partitioned ? "https://app.test" : null },
                r.Host.Clock.UtcNow);
        }

        Assert.Equal("none=1", r.Eval("document.cookie", r.Main.Children[0]));
        string rest = partitioned ? "; Secure; Partitioned" : "; Secure";
        r.Script($"for (const a of ['a=1; SameSite=Strict', 'b=1; SameSite=Lax', 'c=1', 'd=1; SameSite=None']) document.cookie = a + '{rest}'", r.Main.Children[0]);
        Assert.Equal("none=1; d=1", r.Eval("document.cookie", r.Main.Children[0]));
        Assert.Equal(5, jar.Count);
    }

    [Theory]
    [InlineData("data:text/html,<iframe src=https://app.test/v></iframe>", null, "none=1")]
    [InlineData(null, "<iframe src=https://app.test/v></iframe>", "strict=1; lax=1; none=1")]
    [InlineData("https://other.test/m", null, "none=1")]
    public void A_frame_is_judged_by_the_origins_of_the_documents_around_it(string? src, string? srcdoc, string seen)
    {
        var jar = new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow });
        var r = new Rig(cookies: jar).Page("/v", "<p>v</p>").Page("https://other.test/m", "<iframe src=https://app.test/v></iframe>");
        foreach ((string name, CookieSameSite sameSite) in new[] { ("strict", CookieSameSite.Strict), ("lax", CookieSameSite.Lax), ("none", CookieSameSite.None) })
        {
            jar.Add(new Cookie(name, "1", "app.test") { Secure = true, SameSite = sameSite }, r.Host.Clock.UtcNow);
        }

        r.Start(src is null ? $"<iframe srcdoc=\"{srcdoc}\"></iframe>" : $"<iframe src=\"{src}\"></iframe>");
        Assert.Equal(seen, r.Eval("document.cookie", r.Main.Children[0].Children[0]));

        // The request that loaded the inner frame carried the same.
        var sent = r.Resolver.Sent.Last(q => q.Url.AbsolutePath == "/v");
        Assert.Equal(seen, sent.Headers.FirstOrDefault(h => h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase)).Value);
    }
}
