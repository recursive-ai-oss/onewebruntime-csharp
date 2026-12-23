using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// What browsers do with "//# sourceURL=" comments, which no standard requires of a script's name.
public sealed class SourceUrlTests
{
    [Fact]
    public void An_inline_script_is_named_by_its_last_source_URL_comment()
    {
        const string html = "<!doctype html>\n<script>onerror = (m, file, line) => console.log(file.replace(/^.*\\/(?=.)/, ''), line)</script>\n"
            + "<script>\n  nope();\n//# sourceURL=first\n//# sourceURL=named\n</script>\n"
            + "<script>var s = '//# sourceURL=in-a-string'; nope()</script>";
        using HeadlessPage page = Pages.Open(html);
        string[] log = [.. page.Console.Select(m => m.Text).Where(t => !t.StartsWith("Uncaught", System.StringComparison.Ordinal))];
        Assert.Equal("named 4", log[0]);
        Assert.EndsWith(" 8", log[1]);
        Assert.DoesNotContain("in-a-string", log[1]);
    }

    // HTML: a classic script's base URL, not the name it shows in errors, is what import() resolves against.
    [Fact]
    public void An_import_in_a_named_inline_script_resolves_against_the_document()
    {
        MapResolver files = new MapResolver().Add("/m.js", "export default 'module'", "text/javascript");
        using HeadlessPage page = Pages.Open(files, "<!doctype html>\n<script>\nimport('./m.js').then(m => console.log(m.default), e => console.log(e.message))\n//# sourceURL=named\n</script>");
        page.RunUntilIdle();
        Assert.Equal(["module"], page.Console.Select(m => m.Text));
    }
}
