using OnePlatform;
using RecursiveAI.OneWebRuntime.Dom;

namespace UtilitiesApp;

/// <summary>A scripted walk through the form with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>The steps the Chrome trace repeats, in order.</summary>
    public static readonly string[] Steps =
    [
        "mounted", "short name", "name", "dates", "guests", "german", "french", "end before start", "past arrival", "submitted", "submitted invalid",
    ];

    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there after the steps "dates" and "submitted invalid".</param>
    public static IReadOnlyList<string> Run(UtilitiesAppHost app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && step is "dates" or "submitted invalid")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture().SavePng(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }

        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);

        // A date input holds its value as yyyy-mm-dd text; the sample sets it the way a picker would, then the form's input event reports it.
        void SetField(string id, string value) =>
            app.Web.RunScript("(() => { const e = document.getElementById('" + id + "'); e.value = '" + value + "'; e.dispatchEvent(new Event('" + (id == "locale" ? "change" : "input") + "', { bubbles: true })); })()");

        Note("mounted");

        // Typing goes through the window's input, the input event and Zod: a name that is too short is an error until it is long enough.
        app.Click(El("#name"));
        app.Type("A");
        Note("short name");
        app.Type("da");
        Note("name");

        SetField("start", "2026-12-11");
        SetField("end", "2026-12-14");
        app.Settle();
        Note("dates");

        app.Click(El("#guests"));
        app.Type("2");
        Note("guests");

        SetField("locale", "de");
        app.Settle();
        Note("german");
        SetField("locale", "fr");
        app.Settle();
        Note("french");
        SetField("locale", "en");

        SetField("end", "2026-12-10");
        app.Settle();
        Note("end before start");
        SetField("end", "2026-12-14");
        SetField("start", "2026-11-30");
        app.Settle();
        Note("past arrival");
        SetField("start", "2026-12-11");
        app.Settle();

        app.Click(El("#submit"));
        Note("submitted");

        SetField("guests", "9");
        app.Click(El("#submit"));
        Note("submitted invalid");
        return seen;
    }
}
