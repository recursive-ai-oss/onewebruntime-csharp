using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// What an invalid e-mail or URL field says, as observed in Chrome.
public sealed class ValidationMessageTests
{
    [Theory]
    [InlineData("email", "abc", "Please include an '@' in the email address. 'abc' is missing an '@'.")]
    [InlineData("email", "@b.com", "Please enter a part followed by '@'. '@b.com' is incomplete.")]
    [InlineData("email", "a@", "Please enter a part following '@'. 'a@' is incomplete.")]
    [InlineData("email", "a(@b c", "A part followed by '@' should not contain the symbol '('.")]
    [InlineData("email", "a@b@c", "A part following '@' should not contain the symbol '@'.")]
    [InlineData("email", "a@\U0001F600", "A part following '@' should not contain the symbol '\U0001F600'.")]
    [InlineData("email", "a@b..c", "'.' is used at a wrong position in 'b..c'.")]
    [InlineData("email", "a@-b", "Please enter an email address.")]
    [InlineData("email", ".a..b@c", "")]
    [InlineData("email multiple", "a@b.com, c@", "Please enter a part following '@'. 'c@' is incomplete.")]
    [InlineData("email multiple", "a@b.com,", "Please enter a non-empty email address.")]
    [InlineData("email multiple", "a@b.com, c@d.com", "")]
    [InlineData("url", "abc", "Please enter a URL.")]
    public void A_field_says_what_is_wrong_with_it(string type, string value, string message)
    {
        using HeadlessPage page = Pages.Open("<meta charset=utf-8><input id=i type=" + type + "><script>i.value = '" + value + "'; console.log(i.validationMessage)</script>");

        Assert.Equal(message, page.Console.Single().Text);
    }
}
