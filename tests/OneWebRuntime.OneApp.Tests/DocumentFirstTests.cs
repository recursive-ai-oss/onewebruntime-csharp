using OneRender;
using OneRender.Interaction;
using OneRender.Image;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A host that builds the document first and makes its page a moment later (OneApp does).</summary>
public sealed class DocumentFirstTests
{
    [Fact]
    public void Script_works_before_the_page_and_layout_waits_for_it()
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><html><body><p id=\"p\">hi</p></body></html>");
        var context = new ManualSynchronizationContext();
        using var web = WebPage.Attach(document, new WebPageOptions { Url = new Uri("https://app.local/"), SynchronizationContext = context });
        Assert.False(web.HasPage);
        Assert.True(web.RunScript("window.answer = document.getElementById('p').textContent + '!';"));
        Assert.Equal("hi!", web.Script.Engine.ToDisplayString(web.Script.Engine.Evaluate("window.answer")));
        // No page yet: a layout query says so instead of laying the document out with a page of its own.
        var p = web.Document.GetElementById("p")!;
        Assert.Throws<InvalidOperationException>(() => p.GetBoundingClientRect());
        Assert.Throws<InvalidOperationException>(() => web.Page);

        web.AttachPage(InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 }));
        Assert.True(web.HasPage);
        Assert.True(p.GetBoundingClientRect().Width > 0);
        Assert.Throws<InvalidOperationException>(() => web.AttachPage(web.Page));
    }
}
