using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// Numbers in a style value as script reads them back, as observed in Chrome.
public sealed class StyleNumberTests
{
    [Theory]
    [InlineData("letterSpacing", "-0.646666666666px", "-0.646667px")]
    [InlineData("transform", "translateY(-2.43728123456vh)", "translateY(-2.43728vh)")]
    [InlineData("transform", "translateY(-17.000000000000004vh)", "translateY(-17vh)")]
    [InlineData("marginLeft", "-.646666666666px", "-0.646667px")]
    [InlineData("marginLeft", "-50.123456789%", "-50.1235%")]
    [InlineData("marginLeft", "-1234567.891px", "-1.23457e+06px")]
    [InlineData("marginLeft", "+2.123456789px", "2.12346px")]
    [InlineData("marginLeft", "-0.0px", "0px")]
    [InlineData("zIndex", "-5", "-5")]
    public void A_signed_number_reads_back_whole(string property, string set, string read)
    {
        using HeadlessPage page = Pages.Open("<p id=p></p><script>p.style." + property + " = '" + set + "'; console.log(p.style." + property + ")</script>");

        Assert.Equal(read, page.Console.Single().Text);
    }
}
