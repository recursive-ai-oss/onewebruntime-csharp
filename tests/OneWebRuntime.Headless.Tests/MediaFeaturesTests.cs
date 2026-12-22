using System;
using System.Linq;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class MediaFeaturesTests
{
    private const string Page = "<!DOCTYPE html><link rel=stylesheet href=s.css><style>#a{width:10px}@media (hover:hover) and (pointer:fine){#a{display:none}} @media (hover:none){#a{width:20px}}</style><div id=a></div>"
        + "<script>console.log(matchMedia('(hover:none)').matches, document.getElementById('a').offsetWidth, document.getElementById('a').offsetHeight, getComputedStyle(document.getElementById('a')).height)</script>";

    [Theory]
    [InlineData(false, "false 0 0 9px")]
    [InlineData(true, "true 20 7 7px")]
    public void Layout_and_matchMedia_see_the_same_pointer_features(bool noHover, string expected)
    {
        using HeadlessPage page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions
        {
            Resolver = new MapResolver().Add("/index.html", Page).Add("/s.css", "#a{height:7px}@media (hover:hover) and (pointer:fine){#a{height:9px}}"),
            Media = noHover ? new MediaFeatures { PrimaryPointer = PointerCapability.None, Hover = HoverCapability.None, AnyPointer = PointerCapability.None, AnyHover = HoverCapability.None } : null,
        });
        Assert.Equal(expected, string.Join("|", page.Console.Select(m => m.Text)));
    }
}
