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

    [Fact]
    public void Finding_whose_a_rejected_promise_is_runs_no_page_script()
    {
        const string html = "<body><script>"
            + "addEventListener('unhandledrejection', e => { e.preventDefault(); console.log('saw ' + e.reason); });"
            + "function reject(prototype, reason) { const p = Promise.reject(reason); Object.setPrototypeOf(p, prototype); }"
            + "reject({ get constructor() { throw new Error('thrown'); } }, 'throwing getter');"
            + "reject({ get constructor() { console.log('getter ran'); return Promise; } }, 'getter');"
            + "reject(new Proxy({}, { get() { console.log('get ran'); }, getPrototypeOf() { console.log('trap ran'); return null; } }), 'proxy');"
            + "const r = Proxy.revocable(function () {}, {}); r.revoke(); reject({ constructor: r.proxy }, 'revoked');"
            + "</script>";
        using HeadlessPage page = Pages.Open(html);
        page.RunUntilIdle();
        Assert.Equal(["saw throwing getter", "saw getter", "saw proxy", "saw revoked"], page.Console.Select(m => m.Text));
    }
}
