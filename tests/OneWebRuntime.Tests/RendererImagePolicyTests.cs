using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>What the renderer's own pictures are held to by the document's policy, whatever form their address has.</summary>
public sealed class RendererImagePolicyTests
{
    private const string Body = "<style>body{margin:0}#bg{width:20px;height:20px;background-image:url(/bg.png)}</style>" +
        "<img src='/img.png'><img src='//app.test/scheme.png'><img src='plain.png'><div id=bg></div><object data='/o.svg'></object>" +
        "<img src='/vector.svg'>";

    private static string[] Asked(string policy)
    {
        var asked = new SortedSet<string>(StringComparer.Ordinal);
        var store = new OneRender.Image.ImageStore(
            address =>
            {
                asked.Add(address);
                return null;
            },
            "https://app.test/");
        var factory = new OneRenderLayoutFactory { Images = store, Fonts = OneRender.Image.FontProviders.CreateDefault() };
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var sync = new ManualSynchronizationContext();
        var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Layout = factory };
        string meta = policy.Length == 0 ? string.Empty : "<meta http-equiv=Content-Security-Policy content=\"" + policy + "\">";
        MutableDocument document = MutableDocument.Parse("<!doctype html>" + meta + Body);
        var page = new ScriptingContext(host, new Uri("https://app.test/"), document);
        page.RunClassicScript("innerWidth; document.body.getBoundingClientRect()", "t.js");
        sync.RunUntilEmpty();
        factory.Current!.Page.Page.Paint(new OneRender.Painting.DisplayList());
        return asked.ToArray();
    }

    [Fact]
    public void A_forbidden_picture_is_not_read_however_it_is_addressed()
    {
        string[] unrestricted = Asked(string.Empty);
        Assert.Equal(
            ["https://app.test/bg.png", "https://app.test/img.png", "https://app.test/o.svg", "https://app.test/plain.png", "https://app.test/scheme.png", "https://app.test/vector.svg"],
            unrestricted);
        Assert.Empty(Asked("img-src https://elsewhere.test"));
        Assert.Equal(unrestricted, Asked("img-src 'self'"));
    }
}
