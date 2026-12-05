using OnePlatform;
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
    public static IReadOnlyList<string> Run(RouterAppHost app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            app.WaitIdle();
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && Array.IndexOf(CaptureSteps, step) >= 0)
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture().SavePng(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }
        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        void Script(string source) { app.Web.RunScript(source); app.Settle(); }
        Note("mounted");

        // Links and the router's own history entries.
        app.Click(El("#nav a[href=\"/users\"]"));
        Note("users");
        app.Click(El("#user-list a[href=\"/users/1\"]"));
        Note("user 1");
        app.Click(El("#go-grace"));
        Note("navigate to Grace");

        // A form action: validation, then a redirect to the new user.
        app.Click(El("#add-user"));
        Note("new user form");
        app.Click(El("#u-save"));
        Note("saved without a name");
        app.Click(El("#u-name"));
        app.Type("Hopper");
        Script("document.getElementById('u-role').value = 'writer'");
        app.Click(El("#u-save"));
        Note("saved the user");

        // Missing data, a missing route, a loader that throws, a redirect.
        Script("window.__router.navigate('/users/99')");
        Note("no such user");
        Script("window.__router.navigate('/nowhere/at/all')");
        Note("not found");
        Script("window.__router.navigate('/boom')");
        Note("loader threw");
        app.Click(El("#error a"));
        Note("back home from the error");
        app.Click(El("#nav a[href=\"/old\"]"));
        Note("redirected");

        // Search parameters: set by script state, then by a GET form.
        app.Click(El("#nav a[href=\"/search\"]"));
        Note("search");
        app.Click(El("#sort-desc"));
        Note("sorted");
        app.Click(El("#q"));
        app.Type("a");
        app.Click(El("#search-go"));
        Note("searched");

        // A lazy route.
        app.Click(El("#nav a[href=\"/about\"]"));
        Note("about");

        // History: back, forward and go.
        Script("history.back()");
        Note("back");
        Script("history.forward()");
        Note("forward");
        Script("history.go(-3)");
        Note("go back three");

        // Scroll restoration: scroll a long page, leave, come back.
        Script("window.__router.navigate('/long')");
        Note("long page");
        Script("window.scrollTo(0, 600)");
        Note("scrolled");
        Script("document.querySelector('#nav a[href=\"/\"]').click()");
        Note("left the long page");
        Script("history.back()");
        Note("back to the long page");
        return seen;
    }
}
