using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace SvelteApp;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, Action<string>? sink = null, string? captureDirectory = null)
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
                app.Capture(Path.Combine(captureDirectory, (step == "pointer and theme" ? "final" : step.Replace(' ', '-')) + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        Note("mounted");

        // bind:value on a text input: typing goes through the input event, state, and back into the field.
        await app.ClickAsync(El("#todo-text"));
        await app.TypeAsync("Ship it");
        Note("typed a todo");
        await app.PressAsync("Enter");
        Note("Enter adds it");

        // A keyed list: toggling a row (bind:checked), filtering, reordering.
        await app.ClickAsync(El("#todo-list li:nth-child(2) input"));
        Note("toggled the second");
        await app.ClickAsync(El("#filter-open"));
        Note("filtered to open");
        await app.ClickAsync(El("#filter-all"));
        await app.ClickAsync(El("#todo-list li:nth-child(1) .down"));
        Note("moved the first down");

        // A form: bind:value on input, select and textarea, bind:checked, bind:group, validation.
        await app.ClickAsync(El("#f-name"));
        await app.TypeAsync("A");
        await app.ClickAsync(El("#signup-submit"));
        Note("submitted invalid");
        await app.ClickAsync(El("#f-name"));
        await app.TypeAsync("da");
        await app.ClickAsync(El("#f-agree"));
        await app.ClickAsync(El("#f-level-regular"));
        app.RunScript("(() => { const s = document.getElementById('f-role'); s.value = 'writer'; s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        await app.ClickAsync(El("#f-bio"));
        await app.TypeAsync("Hello");
        await app.SettleAsync();
        Note("filled the form");
        await app.ClickAsync(El("#signup-submit"));
        Note("submitted");
        await app.ClickAsync(El("#signup-reset"));
        Note("reset");

        // A transition (Web Animations) with snippets and context; the element leaves when its outro has run.
        await app.ClickAsync(El("#panel-toggle"));
        await app.PumpAsync(() => doc.GetAnimations().Count == 0);   // the fade-in has run, as the Chrome trace waits for it
        Note("panel shown");
        await app.ClickAsync(El("#panel-toggle"));
        await app.PumpAsync(() => doc.QuerySelector("#fade-panel") is null);
        await app.SettleAsync();
        Note("panel hidden");

        // {#await} over fetch.
        await app.ClickAsync(El("#lookup-start"));
        await app.PumpAsync(() => doc.QuerySelector("#lookup-result") is not null);
        await app.SettleAsync();
        Note("lookup resolved");

        // An error boundary.
        await app.ClickAsync(El("#arm"));
        Note("boundary caught");
        await app.ClickAsync(El("#boundary-reset"));
        Note("boundary reset");

        // An action with a ResizeObserver feeding state.
        await app.PumpAsync(() => doc.GetElementById("measure-size")!.TextContent != "unmeasured");
        await app.ClickAsync(El("#measure-toggle"));
        await app.PumpAsync(() => doc.GetElementById("measure-size")!.TextContent == "200x30");
        await app.SettleAsync();
        Note("measured");

        // A custom element compiled from Svelte: its own button, an attribute reflected, an event out.
        Element button = ((Element)El("owr-svelte-counter").ShadowRoot!.QuerySelector("button")!);
        await app.ClickAsync(button);
        Note("custom element clicked");

        // <svelte:window>, pointer events and context.
        await app.PressAsync("Escape");
        Note("escape");
        await app.ClickAsync(El("#pad"));
        await app.ClickAsync(El("#theme-toggle"));
        Note("pointer and theme");
        return seen;
    }
}
