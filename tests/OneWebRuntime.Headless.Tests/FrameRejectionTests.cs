using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// HTML §8.1.7.3 "notify about rejected promises": a rejection is told to the document whose realm the promise is in.
public sealed class FrameRejectionTests
{
    [Fact]
    public void A_frames_unhandled_rejection_is_told_to_the_frame_and_a_removed_frames_to_nobody()
    {
        const string html = "<body><script>"
            + "addEventListener('unhandledrejection', e => console.log('top saw ' + e.reason.message));"
            + "function frame(name) { const f = document.createElement('iframe'); document.body.append(f);"
            + "  f.contentWindow.addEventListener('unhandledrejection', e => console.log(name + ' saw it')); return f; }"
            + "frame('kept').contentWindow.eval(\"Promise.reject(new Error('kept'))\");"
            + "const gone = frame('gone'); gone.contentWindow.eval(\"Promise.reject(new Error('gone'))\"); gone.remove();"
            + "const api = frame('api'); api.contentWindow.navigator.credentials.get({ publicKey: {} }); api.remove();"
            + "Promise.reject(new Error('own'));"
            + "</script>";
        using HeadlessPage page = Pages.Open(html);
        page.RunUntilIdle();
        string[] log = [.. page.Console.Select(m => m.Text.Split('\n')[0])];
        Assert.Equal(["kept saw it", "Uncaught (in promise) Error: kept", "top saw own", "Uncaught (in promise) Error: own"], log);
    }
}
