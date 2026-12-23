using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public class HtmlDocumentAliasTests
{
    [Fact]
    public void HtmlDocument_is_a_second_name_of_Document()
    {
        using HeadlessPage page = Pages.Open("""
            <!doctype html><script>
            console.log(typeof HTMLDocument); console.log(HTMLDocument === Document); console.log(document instanceof HTMLDocument);
            console.log(new DOMParser().parseFromString('<a/>', 'application/xml') instanceof HTMLDocument);
            const d = Object.getOwnPropertyDescriptor(window, 'HTMLDocument'); console.log([d.writable, d.enumerable, d.configurable].join());
            </script>
            """);
        page.RunUntilIdle();
        // An XML document is a Document, so by the standard it is an instance under either name.
        Assert.Equal("function|true|true|true|true,false,true", string.Join("|", page.Console.Select(m => m.Text)));
    }
}
