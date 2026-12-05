using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.PlatformTests;

/// <summary>CSSOM and CSSOM View as C# sees them. These need the page's own style and layout, so only the browser backend runs them here.</summary>
public static class StyleTests
{
    /// <summary>The tests of this area.</summary>
    public static IEnumerable<PlatformTest> All { get; } =
    [
        new("cssom.computed_style", false, ComputedStyle),
        new("cssom.inline_style_declaration", false, InlineStyle),
        new("cssom_view.bounding_client_rect", false, BoundingRect),
    ];

    private static Task ComputedStyle(IPlatformFixture f)
    {
        Document doc = f.Document;
        Window window = doc.DefaultView!;
        Element a = doc.GetElementById("a")!;
        Check.Equal("block", window.GetComputedStyle(a).GetPropertyValue("display"), "a div is display:block");
        a.SetAttribute("style", "color: rgb(255, 0, 0); width: 120px");
        CSSStyleDeclaration computed = window.GetComputedStyle(a);
        Check.Equal("rgb(255, 0, 0)", computed.GetPropertyValue("color"), "computed color");
        Check.Equal("120px", computed.GetPropertyValue("width"), "computed width resolves to a used value");
        return Task.CompletedTask;
    }

    private static Task InlineStyle(IPlatformFixture f)
    {
        var a = (HTMLElement)f.Document.GetElementById("a")!;
        a.Style.SetProperty("margin-left", "4px");
        Check.Equal("4px", a.Style.GetPropertyValue("margin-left"), "inline declaration round trip");
        Check.True(a.GetAttribute("style")!.Contains("margin-left"), "the style attribute reflects the declaration");
        a.Style.RemoveProperty("margin-left");
        Check.Equal("", a.Style.GetPropertyValue("margin-left"), "removed declaration");
        return Task.CompletedTask;
    }

    private static Task BoundingRect(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        a.SetAttribute("style", "width: 100px; height: 20px; margin: 0; padding: 0; border: 0; display: block");
        Geometry.DOMRect rect = a.GetBoundingClientRect();
        Check.Equal(100.0, rect.Width, "getBoundingClientRect width");
        Check.Equal(20.0, rect.Height, "getBoundingClientRect height");
        Check.Equal(rect.Left + 100.0, rect.Right, "right = left + width");
        return Task.CompletedTask;
    }
}
