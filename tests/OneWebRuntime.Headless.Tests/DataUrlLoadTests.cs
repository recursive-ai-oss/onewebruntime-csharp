using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Fetch "scheme fetch": a data: URL carries its own body, so style sheets and images load from it without the host.
public sealed class DataUrlLoadTests
{
    [Fact]
    public void Style_sheets_and_images_load_from_data_urls()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), """
            <!doctype html><link rel=stylesheet href="data:text/css,body{margin:0}"><style>@import url("data:text/css,i{display:block;width:7px}");</style>
            <img id=i src="data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='40' height='30'/%3E"><i id=e></i><script>
            onload = () => console.log(getComputedStyle(document.body).marginTop, i.getBoundingClientRect().width, i.getBoundingClientRect().y, e.getBoundingClientRect().width);
            </script>
            """);
        page.RunUntilIdle();
        Assert.Equal("0px 40 0 7", string.Join("|", page.Console.Select(m => m.Text)));
    }
}
