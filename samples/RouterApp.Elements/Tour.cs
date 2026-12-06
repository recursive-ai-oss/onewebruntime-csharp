using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace RouterApp;

/// <summary>A scripted walk through the router with the window's own input; every observation is the page's <c>__facts()</c> once the router is idle.</summary>
public static class Tour
{
    /// <summary>The steps whose window is captured when a capture directory is given (the Chrome trace snapshots pixels at the same ones).</summary>
    public static readonly string[] CaptureSteps = ["mounted", "saved the user", "searched", "back to the long page"];

    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at <see cref="CaptureSteps"/>.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        async Task Note(string step)
        {
            await app.WaitIdleAsync("window.__router.state.initialized && window.__router.state.navigation.state === 'idle'");
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && Array.IndexOf(CaptureSteps, step) >= 0)
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        async Task Script(string source) { app.RunScript(source); await app.SettleAsync(); }
        await Note("mounted");

        // Links and the router's own history entries.
        await app.ClickAsync(El("#nav a[href=\"/users\"]"));
        await Note("users");
        await app.ClickAsync(El("#user-list a[href=\"/users/1\"]"));
        await Note("user 1");
        await app.ClickAsync(El("#go-grace"));
        await Note("navigate to Grace");

        // A form action: validation, then a redirect to the new user.
        await app.ClickAsync(El("#add-user"));
        await Note("new user form");
        await app.ClickAsync(El("#u-save"));
        await Note("saved without a name");
        await app.ClickAsync(El("#u-name"));
        await app.TypeAsync("Hopper");
        await Script("document.getElementById('u-role').value = 'writer'");
        await app.ClickAsync(El("#u-save"));
        await Note("saved the user");

        // Missing data, a missing route, a loader that throws, a redirect.
        await Script("window.__router.navigate('/users/99')");
        await Note("no such user");
        await Script("window.__router.navigate('/nowhere/at/all')");
        await Note("not found");
        await Script("window.__router.navigate('/boom')");
        await Note("loader threw");
        await app.ClickAsync(El("#error a"));
        await Note("back home from the error");
        await app.ClickAsync(El("#nav a[href=\"/old\"]"));
        await Note("redirected");

        // Search parameters: set by script state, then by a GET form.
        await app.ClickAsync(El("#nav a[href=\"/search\"]"));
        await Note("search");
        await app.ClickAsync(El("#sort-desc"));
        await Note("sorted");
        await app.ClickAsync(El("#q"));
        await app.TypeAsync("a");
        await app.ClickAsync(El("#search-go"));
        await Note("searched");

        // A lazy route.
        await app.ClickAsync(El("#nav a[href=\"/about\"]"));
        await Note("about");

        // History: back, forward and go.
        await Script("history.back()");
        await Note("back");
        await Script("history.forward()");
        await Note("forward");
        await Script("history.go(-3)");
        await Note("go back three");

        // Scroll restoration: scroll a long page, leave, come back.
        await Script("window.__router.navigate('/long')");
        await Note("long page");
        await Script("window.scrollTo(0, 600)");
        await Note("scrolled");
        await Script("document.querySelector('#nav a[href=\"/\"]').click()");
        await Note("left the long page");
        await Script("history.back()");
        await Note("back to the long page");
        return seen;
    }
}
