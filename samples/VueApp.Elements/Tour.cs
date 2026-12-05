using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace VueApp;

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
            // The steps the Chrome trace takes pixel snapshots at.
            string? file = step switch { "mounted" => "mounted", "submitted" => "form", "suspense resolved" => "suspense", "order" => "final", _ => null };
            if (captureDirectory is not null && file is not null)
            {
                Directory.CreateDirectory(captureDirectory);
                app.Capture(Path.Combine(captureDirectory, file + ".png"));
            }
        }
        Document doc = app.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        async Task Script(string source) { app.RunScript(source); await app.SettleAsync(); }
        // Script steps change a control and fire the events a user's choice from its popup would: the popup itself is not drawn.
        Task Choose(string select, string values) => Script("(() => { const s = document.querySelector('" + select + "'); for (const o of s.options) { o.selected = " + values + ".includes(o.value); } s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        Note("mounted");

        // v-model on a text field with .trim: typing goes through the input event, the model, and back; Enter fires the key-modifier handler and the form's submit.
        await app.ClickAsync(El("#name"));
        await app.TypeAsync("  Ada ");
        Note("typed a name");
        await app.PressAsync("Enter");
        Note("Enter");
        await app.ClickAsync(El("#agree"));
        Note("checked agree");
        await Choose("#color", "['blue']");
        Note("chose blue");
        await Choose("#tags", "['a','c']");
        Note("chose two tags");
        await app.ClickAsync(El("#size-s"));
        Note("chose size s");
        await app.ClickAsync(El("#notes"));
        await app.TypeAsync("two words");
        Note("typed notes");
        await app.ClickAsync(El("#age"));
        await app.TypeAsync("42");
        Note("typed age (lazy)");
        await app.ClickAsync(El("#send"));
        Note("submitted");

        // A keyed list: filter, reorder, toggle, add.
        await app.ClickAsync(El("#filter"));
        await app.TypeAsync("ha");
        Note("filtered");
        await app.PressAsync("Backspace");
        await app.PressAsync("Backspace");
        await app.ClickAsync(El("#reverse"));
        Note("reversed");
        await app.ClickAsync(El("#rotate"));
        Note("rotated");
        await app.ClickAsync(El("#items li:nth-child(2)"));
        Note("toggled the second row");
        await app.ClickAsync(El("#new-label"));
        await app.TypeAsync("Echo");
        await app.PressAsync("Enter");
        Note("added Echo");

        // v-if, v-else, v-show.
        await app.ClickAsync(El("#toggle-shown"));
        Note("hid");
        await app.ClickAsync(El("#toggle-shown"));
        Note("showed");

        // Teleport.
        await app.ClickAsync(El("#toggle-portal"));
        Note("portal shown");

        // Transition: the element appears, runs its CSS transition and Vue removes the classes when it ends.
        await app.ClickAsync(El("#toggle-fade"));
        await app.PumpAsync(() => doc.GetElementById("fader") is { } f && f.ClassName.Length == 0);
        Note("fade entered");
        await app.ClickAsync(El("#toggle-fade"));
        await app.PumpAsync(() => doc.GetElementById("fader") is null);
        Note("fade left");

        // KeepAlive: a tab's state survives switching away and back.
        await app.ClickAsync(El(".tab-inc"));
        await app.ClickAsync(El(".tab-inc"));
        await app.ClickAsync(El("#tab-b"));
        await app.ClickAsync(El(".tab-inc"));
        Note("tab B counted");
        await app.ClickAsync(El("#tab-a"));
        Note("back to tab A");

        // Suspense: the fallback shows while the async setup fetches, then the content.
        // The async component waits for a gate the tour holds, so the fallback can be observed without a race against the fetch.
        await Script("window.__remoteGate = new Promise((resolve) => { window.__openRemoteGate = resolve; });");
        await app.ClickAsync(El("#toggle-suspense"));
        Note("suspense pending");
        await Script("window.__openRemoteGate();");
        await app.PumpAsync(() => doc.GetElementById("remote") is not null);
        await app.SettleAsync();
        Note("suspense resolved");

        // provide/inject, v-model on a component with its emit, the error boundary.
        await app.ClickAsync(El("#flip"));
        Note("theme flipped");
        await app.ClickAsync(El("#stepper-up"));
        Note("stepper bumped");
        await app.ClickAsync(El("#arm"));
        Note("boundary caught");
        await app.ClickAsync(El("#disarm"));
        Note("boundary cleared");

        // Event modifiers.
        await app.ClickAsync(El("#inner"));
        await app.ClickAsync(El("#outer-only"));
        await app.ClickAsync(El("#once"));
        await app.ClickAsync(El("#once"));
        await app.ClickAsync(El("#link"));
        Note("modifiers");

        // Ordering of watchers, hooks and promise jobs after one change.
        await app.ClickAsync(El("#order"));
        await app.PumpAsync(() => doc.GetElementById("order-log")!.TextContent!.Length > 0);
        Note("order");
        return seen;
    }
}
