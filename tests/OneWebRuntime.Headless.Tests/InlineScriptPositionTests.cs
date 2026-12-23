using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

public sealed class InlineScriptPositionTests
{
    // HTML "report an exception": an error in an inline script is at a line of the document, not of the script.
    [Fact]
    public void An_error_in_an_inline_script_is_reported_at_its_place_in_the_document()
    {
        const string Html = "<!doctype html>\r\n<body>\r\n<script>var same = 1;\nnope();</script>\r\n<p></p>\r\n<script>var same = 1;\nnope();</script>\r\n  <script>\r\n\r\n    other();</script>";
        using HeadlessPage page = Pages.Open(new MapResolver(), Html);
        page.RunUntilIdle();
        Assert.Collection(page.UncaughtErrors,
            e => Assert.Equal(("https://headless.test/index.html", 4, 1), (e.Source, e.Line, e.Column)),
            e => Assert.Equal(("https://headless.test/index.html", 7, 1), (e.Source, e.Line, e.Column)),
            e => Assert.Equal(("https://headless.test/index.html", 10, 5), (e.Source, e.Line, e.Column)));
    }

    [Fact]
    public void An_error_a_built_in_throws_is_at_the_script_that_called_it()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<!doctype html>\n<script>\nJSON.parse('{');</script>");
        page.RunUntilIdle();
        Assert.Equal(("https://headless.test/index.html", 3), (page.UncaughtErrors[0].Source, page.UncaughtErrors[0].Line));
    }
}
