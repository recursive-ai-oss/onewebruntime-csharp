using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public class StorageAccessTests
{
    private const string Ask = "window.r = [];" +
        "document.hasStorageAccess().then(v => r.push('has ' + v), e => r.push('has ' + e.name));" +
        "document.requestStorageAccess().then(() => r.push('granted'), e => r.push(e.name));";

    private static TargetNavigationTests.Rig Framed(string frameAddress, string frame, string attributes = "") =>
        new TargetNavigationTests.Rig()
            .Page(frameAddress, frame + "<script>" + Ask + "</script>")
            .Start("<iframe " + attributes + " src='" + frameAddress + "'></iframe>");

    private static string Answers(TargetNavigationTests.Rig r, string window = "frames[0]") => r.Eval(window + ".r ? " + window + ".r.join() : ''");

    [Fact]
    public void A_top_level_document_has_access()
    {
        var r = new TargetNavigationTests.Rig().Start("<p>");
        r.Script(Ask);
        Assert.Equal("has true,granted", r.Eval("r.join()"));
    }

    [Fact]
    public void A_frame_of_the_same_site_has_access()
    {
        var r = new TargetNavigationTests.Rig()
            .Page("https://sub.app.test/f", "<script>" + Ask + "r.push = x => (Array.prototype.push.call(r, x), parent.postMessage(r.join(), '*'));</script>")
            .Start("<script>onmessage = e => window.got = e.data;</script><iframe src='https://sub.app.test/f'></iframe>");
        Assert.Equal("has true,granted", r.Eval("got"));
    }

    // The answers of a frame of another origin reach the page as a message.
    private static TargetNavigationTests.Rig OtherSite(string attributes, string before = "") =>
        new TargetNavigationTests.Rig()
            .Page("https://other.example/f", "<script>" + before + "Promise.allSettled([document.hasStorageAccess(), document.requestStorageAccess()])" +
                ".then(a => parent.postMessage(a.map(x => x.status == 'fulfilled' ? String(x.value) : x.reason.name).join(), '*'));</script>")
            .Start("<script>onmessage = e => window.got = e.data;</script><iframe " + attributes + " src='https://other.example/f'></iframe>");

    [Theory]
    [InlineData("")]
    [InlineData("sandbox='allow-scripts'")]
    [InlineData("sandbox='allow-scripts allow-same-origin'")]
    public void A_frame_of_another_site_is_refused(string attributes)
    {
        var r = OtherSite(attributes);
        Assert.Equal("false,NotAllowedError", r.Eval("got"));
    }

    [Fact]
    public void A_sandboxed_frame_of_the_same_site_needs_the_keyword()
    {
        var r = Framed("/f", "", "sandbox='allow-scripts allow-same-origin'");
        Assert.Equal("NotAllowedError,has true", Answers(r));
        r = Framed("/f", "", "sandbox='allow-scripts allow-same-origin allow-storage-access-by-user-activation'");
        Assert.Equal("has true,granted", Answers(r));
    }

    [Fact]
    public void A_refusal_consumes_the_user_activation()
    {
        var r = new TargetNavigationTests.Rig()
            .Page("https://other.example/f", "<script>onmessage = () => document.requestStorageAccess().catch(e => " +
                "parent.postMessage(e.name + ' ' + navigator.userActivation.isActive, '*'));</script>")
            .Start("<script>onmessage = e => window.got = e.data;</script><iframe src='https://other.example/f'></iframe>");
        r.Activate();
        r.Script("frames[0].postMessage('go', '*')");
        Assert.Equal("NotAllowedError false", r.Eval("got"));
        Assert.Equal("false", r.Eval("String(navigator.userActivation.isActive)"));
    }

    [Fact]
    public void A_document_that_is_not_fully_active_is_an_error()
    {
        var r = new TargetNavigationTests.Rig().Start("<p>");
        r.Script("window.r = []; const d = document.implementation.createHTMLDocument('');" +
            "d.hasStorageAccess().catch(e => r.push(e.name)); d.requestStorageAccess().catch(e => r.push(e.name));");
        Assert.Equal("InvalidStateError,InvalidStateError", r.Eval("r.join()"));
    }
}
