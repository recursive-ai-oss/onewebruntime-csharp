using System;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class NoscriptTests
{
    [Fact]
    public void With_scripting_off_noscript_holds_elements()
    {
        using var page = HeadlessPage.Load(new Uri("https://app.test/index.html"), new HeadlessOptions
        {
            Resolver = new MapResolver().Add("/index.html", "<p>"),
            Settings = new PageSettings { ScriptingEnabled = false },
        });

        var count = page.RunOnLoop(() =>
        {
            var noscript = (HTMLElement)page.Script.DocumentObject!.CreateElement("noscript");
            noscript.InnerHTML = "<div></div>";
            return noscript.ChildElementCount;
        });

        Assert.Equal(1u, count);
    }
}
