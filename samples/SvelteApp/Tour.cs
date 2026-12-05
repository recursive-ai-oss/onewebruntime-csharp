using OnePlatform;
using RecursiveAI.OneWebRuntime.Dom;

namespace SvelteApp;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static IReadOnlyList<string> Run(SvelteAppHost app, Action<string>? sink = null, string? captureDirectory = null)
    {
        var seen = new List<string>();
        void Note(string step)
        {
            string line = step + ": " + app.Facts()!.ToJsonString();
            seen.Add(line);
            sink?.Invoke(line);
            if (captureDirectory is not null && step is "mounted" or "filled the form" or "panel shown" or "pointer and theme")
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture().SavePng(Path.Combine(captureDirectory, (step == "pointer and theme" ? "final" : step.Replace(' ', '-')) + ".png"));
            }
        }
        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        Note("mounted");

        // bind:value on a text input: typing goes through the input event, state, and back into the field.
        app.Click(El("#todo-text"));
        app.Type("Ship it");
        Note("typed a todo");
        app.Press(Key.Enter);
        Note("Enter adds it");

        // A keyed list: toggling a row (bind:checked), filtering, reordering.
        app.Click(El("#todo-list li:nth-child(2) input"));
        Note("toggled the second");
        app.Click(El("#filter-open"));
        Note("filtered to open");
        app.Click(El("#filter-all"));
        app.Click(El("#todo-list li:nth-child(1) .down"));
        Note("moved the first down");

        // A form: bind:value on input, select and textarea, bind:checked, bind:group, validation.
        app.Click(El("#f-name"));
        app.Type("A");
        app.Click(El("#signup-submit"));
        Note("submitted invalid");
        app.Click(El("#f-name"));
        app.Type("da");
        app.Click(El("#f-agree"));
        app.Click(El("#f-level-regular"));
        app.Web.RunScript("(() => { const s = document.getElementById('f-role'); s.value = 'writer'; s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        app.Click(El("#f-bio"));
        app.Type("Hello");
        app.Settle();
        Note("filled the form");
        app.Click(El("#signup-submit"));
        Note("submitted");
        app.Click(El("#signup-reset"));
        Note("reset");

        // A transition (Web Animations) with snippets and context; the element leaves when its outro has run.
        app.Click(El("#panel-toggle"));
        app.Pump(() => doc.GetAnimations().Count == 0);   // the fade-in has run, as the Chrome trace waits for it
        Note("panel shown");
        app.Click(El("#panel-toggle"));
        app.Pump(() => doc.QuerySelector("#fade-panel") is null);
        app.Settle();
        Note("panel hidden");

        // {#await} over fetch.
        app.Click(El("#lookup-start"));
        app.Pump(() => doc.QuerySelector("#lookup-result") is not null);
        app.Settle();
        Note("lookup resolved");

        // An error boundary.
        app.Click(El("#arm"));
        Note("boundary caught");
        app.Click(El("#boundary-reset"));
        Note("boundary reset");

        // An action with a ResizeObserver feeding state.
        app.Pump(() => doc.GetElementById("measure-size")!.TextContent != "unmeasured");
        app.Click(El("#measure-toggle"));
        app.Pump(() => doc.GetElementById("measure-size")!.TextContent == "200x30");
        app.Settle();
        Note("measured");

        // A custom element compiled from Svelte: its own button, an attribute reflected, an event out.
        Element button = ((Element)El("owr-svelte-counter").ShadowRoot!.QuerySelector("button")!);
        app.Click(button);
        Note("custom element clicked");

        // <svelte:window>, pointer events and context.
        app.Press(Key.Escape);
        Note("escape");
        app.Click(El("#pad"));
        app.Click(El("#theme-toggle"));
        Note("pointer and theme");
        return seen;
    }
}
