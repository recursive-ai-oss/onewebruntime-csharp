using System.Linq;
using RecursiveAI.OneWebRuntime.Host;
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

    // As browsers report it: an error object where it was made, any other value where it was thrown or rejected.
    [Fact]
    public void An_error_is_at_its_creation_and_any_other_value_at_the_throw()
    {
        const string Html = "<!doctype html>\n<script>\nlet kept; try { null.x } catch (e) { kept = e }\nsetTimeout(() => {\n    throw kept\n}, 0)\nsetTimeout(() => {\n  throw 5 }, 0)\nconst made = new Error('m');\nPromise.reject(made);\n  Promise.reject(7);</script>";
        using HeadlessPage page = Pages.Open(new MapResolver(), Html);
        page.RunUntilIdle();
        Assert.Equal([(3, 22), (8, 3)], page.UncaughtErrors.Select(e => (e.Line, e.Column)));
        Assert.Equal(
            [("https://headless.test/index.html", 9, 14), ("https://headless.test/index.html", 11, 11)],
            page.Console.Where(m => m.Text.StartsWith("Uncaught (in promise)", System.StringComparison.Ordinal)).Select(m => (m.Source, m.Line, m.Column)));
    }

    // An error object made in one script, or in eval code, and thrown by another is at the throw.
    [Fact]
    public void An_error_thrown_by_another_script_is_at_the_throw()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<!doctype html>\n<script>function make() { return new Error('m') }</script>\n<script>\nlet a; try { eval('null.x') } catch (e) { a = e }\nsetTimeout(() => {  throw a }, 0)\nconst b = make()\nsetTimeout(() => { throw b }, 0)</script>");
        page.RunUntilIdle();
        Assert.Equal([(5, 21), (7, 20)], page.UncaughtErrors.Select(e => (e.Line, e.Column)));
    }

    [Fact]
    public void An_inline_module_is_placed_in_the_document_too()
    {
        using HeadlessPage page = Pages.Open(new MapResolver(), "<!doctype html>\n<script type=module>await Promise.reject(new Error('m'));</script>\n<script type=module>\n  Promise.reject(new Error('n'));</script>");
        page.RunUntilIdle();
        Assert.Equal(("https://headless.test/index.html", 2, 42), (page.UncaughtErrors[0].Source, page.UncaughtErrors[0].Line, page.UncaughtErrors[0].Column));
        ConsoleMessage rejection = Assert.Single(page.Console, m => m.Text.StartsWith("Uncaught (in promise) Error: n", System.StringComparison.Ordinal));
        Assert.Equal(("https://headless.test/index.html", 4, 18), (rejection.Source, rejection.Line, rejection.Column));
    }
}
