using System.IO;
using System.Text.Json.Nodes;
using RecursiveAI.OneWebRuntime.Oracle.Sites;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

/// <summary>What a page is compared with.</summary>

public class SiteReferenceTests
{
    [Fact]
    public void APageChromeGaveNoAnswerForIsNotCompared()
    {
        string output = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string page = Directory.CreateDirectory(Path.Combine(output, "page")).FullName;
            new SiteResult { Status = "hang", Detail = "The operation has timed out." }.Save(Path.Combine(page, "chrome.json"));
            new SiteResult { Status = "ok" }.Save(Path.Combine(page, "owr.json"));

            SitesReport.Write(output, ["page"]);

            Assert.Equal("page\tno-chrome\t-\tnan\tnan\tnan\tnan\t\t", File.ReadAllLines(Path.Combine(output, "report.tsv"))[1]);
            Assert.Contains("0 match", File.ReadAllText(Path.Combine(output, "report.md")));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }
    }

    [Fact]
    public void ABinaryRequestBodyIsReadAsNone()
    {
        Assert.Equal("a=1", ChromeSide.PostText(JsonNode.Parse("""{"postData":"a=1"}""")!));
        Assert.Null(ChromeSide.PostText(JsonNode.Parse("""{"postData":"\udfaa"}""")!));
        Assert.Null(ChromeSide.PostText(JsonNode.Parse("{}")!));
    }
}
