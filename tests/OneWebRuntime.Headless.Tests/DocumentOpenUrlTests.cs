using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML §8.4.2 (document open steps): the URL of a document that another document's script opens.
public sealed class DocumentOpenUrlTests
{
    [Fact]
    public void A_frame_opened_by_its_parent_takes_the_parents_URL_without_the_fragment()
    {
        const string html = "<body><script>"
            + "location.hash = 'part'; const f = document.createElement('iframe'); document.body.append(f);"
            + "const d = f.contentDocument, w = f.contentWindow; const before = w.location.href; d.open(); d.close();"
            + "console.log(before, w.location.href === location.href.split('#')[0], d.URL === w.location.href);"
            + "w.history.replaceState(null, '', location.href); console.log(w.location.href === location.href)"
            + "</script>";
        using HeadlessPage page = Pages.Open(html);
        Assert.Equal("about:blank true true,true", string.Join(",", page.Console.Select(m => m.Text)));
    }
}
