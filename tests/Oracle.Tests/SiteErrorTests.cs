using System.Linq;
using RecursiveAI.OneWebRuntime.Oracle.Sites;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

/// <summary>Which of our errors a real page's comparison counts as new.</summary>
public class SiteErrorTests
{
    private const string Message = "TypeError: Cannot read properties of null (reading 'a')";
    private const string Script = "https://example.test/app.js";

    private static int New((string Text, string Source, int Line)[] chrome, params (string Text, string Source, int Line)[] ours)
    {
        SiteResult reference = new(), other = new();
        reference.Errors.AddRange(chrome.Select(e => SiteResult.Error(e.Text, e.Source, e.Line, 1)));
        other.Errors.AddRange(ours.Select(e => SiteResult.Error(e.Text, e.Source, e.Line, 2)));
        return SitesReport.NewErrors(reference, other).Count();
    }

    [Fact]
    public void TheSameMessageElsewhereInTheSameScriptIsExcused() =>
        Assert.Equal(0, New([("Uncaught " + Message, Script, 9)], (Message, Script, 2)));

    [Fact]
    public void AnInlineScriptIsInItsDocument() =>
        Assert.Equal(0, New([(Message, "https://example.test/", 6)], (Message, "https://example.test/#inline-script-2", 1)));

    [Fact]
    public void AnotherMessageIsNotExcused() =>
        Assert.Equal(1, New([(Message, Script, 9)], ("TypeError: Cannot read properties of null (reading 'b')", Script, 2)));

    [Fact]
    public void AnotherScriptIsNotExcused() =>
        Assert.Equal(1, New([(Message, Script, 9)], (Message, "https://example.test/other.js", 2)));

    [Fact]
    public void OneOfChromesErrorsExcusesOneOfOurs() =>
        Assert.Equal(1, New([(Message, Script, 9)], (Message, Script, 2), (Message, Script, 3)));

    [Fact]
    public void AnErrorMatchedByPlaceExcusesNoSecondOne() =>
        Assert.Equal(1, New([(Message, Script, 9)], (Message, Script, 9), (Message, Script, 3)));

    [Fact]
    public void AnErrorOnlyChromesSecondLoadRaisesIsNotNew()
    {
        Assert.Equal(0, NewWithSecond([], [(Message, Script, 9)], (Message, Script, 9)));
        Assert.Equal(1, NewWithSecond([], [(Message, Script, 9)], (Message, "https://example.test/other.js", 9)));
    }

    [Fact]
    public void AnErrorBothLoadsRaiseOnceAccountsForOneOfOurs() =>
        Assert.Equal(1, NewWithSecond([(Message, Script, 9)], [(Message, Script, 9)], (Message, Script, 2), (Message, Script, 3)));

    private static int NewWithSecond((string Text, string Source, int Line)[] first, (string Text, string Source, int Line)[] second,
        params (string Text, string Source, int Line)[] ours) =>
        SitesReport.NewErrors(Result(first, 1), Result(ours, 2), Result(second, 1)).Count();

    private static SiteResult Result((string Text, string Source, int Line)[] errors, int column)
    {
        SiteResult result = new();
        result.Errors.AddRange(errors.Select(e => SiteResult.Error(e.Text, e.Source, e.Line, column)));
        return result;
    }
}
