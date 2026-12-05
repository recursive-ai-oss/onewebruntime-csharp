using OnePlatform;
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
    public static IReadOnlyList<string> Run(MaterialAppHost app, Action<string>? sink = null, string? captureDirectory = null, string? probe = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (probe is not null)
            {
                sink?.Invoke("probe: " + app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(probe)));
            }
            string? file = step switch { "mounted" => "mounted", "typed a valid name" => "form", "dialog open" => "dialog", _ => null };
            if (captureDirectory is not null && file is not null)
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture().SavePng(Path.Combine(captureDirectory, file + ".png"));
            }
        }
        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        // A click focuses a field a turn or more later (the component moves focus to its input when the click reaches it); text typed before that goes to the
        // element focused before. Wait for the focus, the state a user would see, before typing.
        void FocusIn(string selector) => app.WaitFor("document.activeElement === document.querySelector('" + selector + "')");
        Note("mounted");

        // A text field: typing, then the constraint (minlength and required) as the field reports it.
        app.Click(El("#name"));
        FocusIn("#name");
        app.Type("Al");
        // Wait for the state the step reports (the field's value and its validity), not for a time: typing is delivered turn by turn and a loaded machine takes longer.
        app.WaitFor("document.querySelector('#name').value === 'Al' && document.querySelector('#name').validity.valid === false");
        Note("typed a short name");
        app.Press(Key.Tab);
        Note("Tab leaves the name");
        // The same spot again: past the double-click interval, or the press would select the word and the next typing would replace it.
        app.Pause(600);
        app.Click(El("#name"));
        FocusIn("#name");
        app.Type("a");
        app.WaitFor("document.querySelector('#name').value === 'Ala' && document.querySelector('#name').validity.valid === true");
        Note("typed a valid name");
        app.Click(El("#email"));
        FocusIn("#email");
        app.Type("not-an-address");
        Note("typed a bad email");

        // Choices.
        app.Click(El("#agree"));
        Note("checked agree");
        app.Click(El("#notify"));
        Note("switched notify");
        app.Click(El("#size-s"));
        Note("chose size s");
        app.Press(Key.ArrowDown);
        Note("ArrowDown in the radio group");
        app.Click(El("#chip-a"));
        Note("selected chip a");
        app.Click(El("#fav"));
        Note("toggled the icon button");

        // Tabs and the slider by keyboard.
        app.Click(El("#tab-two"));
        Note("clicked the second tab");
        app.Press(Key.ArrowRight);
        Note("ArrowRight in the tabs");
        app.Click(El("#volume"));
        Note("clicked the slider");
        for (int i = 0; i < 5; i++) app.Press(Key.ArrowRight);
        Note("ArrowRight five times on the slider");

        // The menu and the dialog.
        app.Click(El("#menu-button"));
        app.WaitFor("window.__events.includes('menu:opened')");
        Note("menu open");
        app.Press(Key.ArrowDown);
        app.Press(Key.Enter);
        app.WaitFor("window.__events.includes('menu:closed')");
        Note("menu item chosen");
        app.Click(El("#open-dialog"));
        app.WaitFor("window.__events.includes('dialog:opened')");
        Note("dialog open");
        app.Press(Key.Escape);
        app.WaitFor("window.__events.includes('dialog:closed')");
        Note("dialog closed by Escape");

        app.Click(El("#submit"));
        Note("submitted");
        return seen;
    }
}
