using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace MaterialApp;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    /// <param name="probe">A script expression evaluated after every step whose result is passed to <paramref name="sink"/> as <c>probe: ...</c>, for looking at one thing the facts do not carry.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null, string? probe = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (probe is not null)
            {
                sink?.Invoke("probe: " + app.Evaluate(probe));
            }
            string? file = step switch { "mounted" => "mounted", "typed a valid name" => "form", "dialog open" => "dialog", _ => null };
            if (captureDirectory is not null && file is not null)
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, file + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        // A click focuses a field a turn or more later (the component moves focus to its input when the click reaches it); text typed before that goes to the
        // element focused before. Wait for the focus, the state a user would see, before typing.
        async Task FocusIn(string selector) => await app.WaitForAsync("document.activeElement === document.querySelector('" + selector + "')");
        Note("mounted");

        // A text field: typing, then the constraint (minlength and required) as the field reports it.
        await app.ClickAsync(El("#name"));
        await FocusIn("#name");
        await app.TypeAsync("Al");
        // Wait for the state the step reports (the field's value and its validity), not for a time: typing is delivered turn by turn and a loaded machine takes longer.
        await app.WaitForAsync("document.querySelector('#name').value === 'Al' && document.querySelector('#name').validity.valid === false");
        Note("typed a short name");
        await app.PressAsync("Tab");
        Note("Tab leaves the name");
        // The same spot again: past the double-click interval, or the press would select the word and the next typing would replace it.
        await app.PauseAsync(600);
        await app.ClickAsync(El("#name"));
        await FocusIn("#name");
        await app.TypeAsync("a");
        await app.WaitForAsync("document.querySelector('#name').value === 'Ala' && document.querySelector('#name').validity.valid === true");
        Note("typed a valid name");
        await app.ClickAsync(El("#email"));
        await FocusIn("#email");
        await app.TypeAsync("not-an-address");
        Note("typed a bad email");

        // Choices.
        await app.ClickAsync(El("#agree"));
        Note("checked agree");
        await app.ClickAsync(El("#notify"));
        Note("switched notify");
        await app.ClickAsync(El("#size-s"));
        Note("chose size s");
        await app.PressAsync("ArrowDown");
        Note("ArrowDown in the radio group");
        await app.ClickAsync(El("#chip-a"));
        Note("selected chip a");
        await app.ClickAsync(El("#fav"));
        Note("toggled the icon button");

        // Tabs and the slider by keyboard.
        await app.ClickAsync(El("#tab-two"));
        Note("clicked the second tab");
        await app.PressAsync("ArrowRight");
        Note("ArrowRight in the tabs");
        await app.ClickAsync(El("#volume"));
        Note("clicked the slider");
        for (int i = 0; i < 5; i++) await app.PressAsync("ArrowRight");
        Note("ArrowRight five times on the slider");

        // The menu and the dialog.
        await app.ClickAsync(El("#menu-button"));
        await app.WaitForAsync("window.__events.includes('menu:opened')");
        Note("menu open");
        await app.PressAsync("ArrowDown");
        await app.PressAsync("Enter");
        await app.WaitForAsync("window.__events.includes('menu:closed')");
        Note("menu item chosen");
        await app.ClickAsync(El("#open-dialog"));
        await app.WaitForAsync("window.__events.includes('dialog:opened')");
        Note("dialog open");
        await app.PressAsync("Escape");
        await app.WaitForAsync("window.__events.includes('dialog:closed')");
        Note("dialog closed by Escape");

        await app.ClickAsync(El("#submit"));
        Note("submitted");
        return seen;
    }
}
