using RecursiveAI.OneWebRuntime.Corpus;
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
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null)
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
                app.Capture(Path.Combine(captureDirectory, step.Replace(' ', '-') + ".png"));
            }
        }

        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);

        // A date input holds its value as yyyy-mm-dd text; the sample sets it the way a picker would, then the form's input event reports it.
        void SetField(string id, string value) =>
            app.RunScript("(() => { const e = document.getElementById('" + id + "'); e.value = '" + value + "'; e.dispatchEvent(new Event('" + (id == "locale" ? "change" : "input") + "', { bubbles: true })); })()");

        Note("mounted");

        // Typing goes through the window's input, the input event and Zod: a name that is too short is an error until it is long enough.
        await app.ClickAsync(El("#name"));
        await app.TypeAsync("A");
        Note("short name");
        await app.TypeAsync("da");
        Note("name");

        SetField("start", "2026-12-11");
        SetField("end", "2026-12-14");
        await app.SettleAsync();
        Note("dates");

        await app.ClickAsync(El("#guests"));
        await app.TypeAsync("2");
        Note("guests");

        SetField("locale", "de");
        await app.SettleAsync();
        Note("german");
        SetField("locale", "fr");
        await app.SettleAsync();
        Note("french");
        SetField("locale", "en");

        SetField("end", "2026-12-10");
        await app.SettleAsync();
        Note("end before start");
        SetField("end", "2026-12-14");
        SetField("start", "2026-11-30");
        await app.SettleAsync();
        Note("past arrival");
        SetField("start", "2026-12-11");
        await app.SettleAsync();

        await app.ClickAsync(El("#submit"));
        Note("submitted");

        SetField("guests", "9");
        await app.ClickAsync(El("#submit"));
        Note("submitted invalid");
        return seen;
    }
}
