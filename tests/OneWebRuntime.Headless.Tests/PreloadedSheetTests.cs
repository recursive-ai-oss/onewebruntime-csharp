using System;
using RecursiveAI.OneWebRuntime.Headless;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// A sheet that was preloaded applies the moment a link asks for it, as browsers do: pages read its custom properties right after.
public sealed class PreloadedSheetTests
{
    [Theory]
    [InlineData("l.rel = 'stylesheet'")]
    [InlineData("const s = document.createElement('link'); s.rel = 'stylesheet'; s.href = '/a.css'; document.head.appendChild(s)")]
    public void A_preloaded_style_sheet_applies_at_once(string use)
    {
        var files = new MapResolver().Add("/a.css", ":root { --a: yes }", "text/css").Add("/index.html", """
            <head></head><body><script>
              const l = document.createElement('link'); l.rel = 'preload'; l.as = 'style'; l.href = '/a.css';
              l.onload = () => { l.onload = null; USE; console.log('[' + getComputedStyle(document.body).getPropertyValue('--a').trim() + ']'); };
              document.head.appendChild(l);
            </script>
            """.Replace("USE", use, StringComparison.Ordinal));
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/index.html"), new HeadlessOptions { Resolver = files });
        page.RunUntilIdle();
        Assert.Equal("[yes]", Assert.Single(page.Console).Text);
    }
}
