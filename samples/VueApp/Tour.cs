using OnePlatform;
using RecursiveAI.OneWebRuntime.Dom;

namespace VueApp;

/// <summary>A scripted walk through the page with the window's own input; every observation is the page's <c>__facts()</c>.</summary>
public static class Tour
{
    /// <summary>Runs the tour and returns what it saw, one <c>label: json</c> line per observation.</summary>
    /// <param name="app">A mounted app.</param>
    /// <param name="sink">Called with each line as it is made.</param>
    /// <param name="captureDirectory">When set, a PNG of the window is written there at the steps the Chrome trace takes pixel snapshots at.</param>
    public static IReadOnlyList<string> Run(VueAppHost app, Action<string>? sink = null, string? captureDirectory = null)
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
                app.Capture().SavePng(Path.Combine(captureDirectory, file + ".png"));
            }
        }
        Document doc = app.Web.Document;
        Element El(string selector) => doc.QuerySelector(selector) ?? throw new InvalidOperationException("No element matches " + selector);
        void Script(string source) { app.Web.RunScript(source, "tour.js"); app.Settle(); }
        // Script steps change a control and fire the events a user's choice from its popup would: the popup itself is not drawn.
        void Choose(string select, string values) => Script("(() => { const s = document.querySelector('" + select + "'); for (const o of s.options) { o.selected = " + values + ".includes(o.value); } s.dispatchEvent(new Event('change', { bubbles: true })); })()");
        Note("mounted");

        // v-model on a text field with .trim: typing goes through the input event, the model, and back; Enter fires the key-modifier handler and the form's submit.
        app.Click(El("#name"));
        app.Type("  Ada ");
        Note("typed a name");
        app.Press(Key.Enter);
        Note("Enter");
        app.Click(El("#agree"));
        Note("checked agree");
        Choose("#color", "['blue']");
        Note("chose blue");
        Choose("#tags", "['a','c']");
        Note("chose two tags");
        app.Click(El("#size-s"));
        Note("chose size s");
        app.Click(El("#notes"));
        app.Type("two words");
        Note("typed notes");
        app.Click(El("#age"));
        app.Type("42");
        Note("typed age (lazy)");
        app.Click(El("#send"));
        Note("submitted");

        // A keyed list: filter, reorder, toggle, add.
        app.Click(El("#filter"));
        app.Type("ha");
        Note("filtered");
        app.Press(Key.Backspace);
        app.Press(Key.Backspace);
        app.Click(El("#reverse"));
        Note("reversed");
        app.Click(El("#rotate"));
        Note("rotated");
        app.Click(El("#items li:nth-child(2)"));
        Note("toggled the second row");
        app.Click(El("#new-label"));
        app.Type("Echo");
        app.Press(Key.Enter);
        Note("added Echo");

        // v-if, v-else, v-show.
        app.Click(El("#toggle-shown"));
        Note("hid");
        app.Click(El("#toggle-shown"));
        Note("showed");

        // Teleport.
        app.Click(El("#toggle-portal"));
        Note("portal shown");

        // Transition: the element appears, runs its CSS transition and Vue removes the classes when it ends.
        app.Click(El("#toggle-fade"));
        app.Pump(() => doc.GetElementById("fader") is { } f && f.ClassName.Length == 0);
        Note("fade entered");
        app.Click(El("#toggle-fade"));
        app.Pump(() => doc.GetElementById("fader") is null);
        Note("fade left");

        // KeepAlive: a tab's state survives switching away and back.
        app.Click(El(".tab-inc"));
        app.Click(El(".tab-inc"));
        app.Click(El("#tab-b"));
        app.Click(El(".tab-inc"));
        Note("tab B counted");
        app.Click(El("#tab-a"));
        Note("back to tab A");

        // Suspense: the fallback shows while the async setup fetches, then the content.
        // The async component waits for a gate the tour holds, so the fallback can be observed without a race against the fetch.
        Script("window.__remoteGate = new Promise((resolve) => { window.__openRemoteGate = resolve; });");
        app.Click(El("#toggle-suspense"));
        Note("suspense pending");
        Script("window.__openRemoteGate();");
        app.Pump(() => doc.GetElementById("remote") is not null);
        app.Settle();
        Note("suspense resolved");

        // provide/inject, v-model on a component with its emit, the error boundary.
        app.Click(El("#flip"));
        Note("theme flipped");
        app.Click(El("#stepper-up"));
        Note("stepper bumped");
        app.Click(El("#arm"));
        Note("boundary caught");
        app.Click(El("#disarm"));
        Note("boundary cleared");

        // Event modifiers.
        app.Click(El("#inner"));
        app.Click(El("#outer-only"));
        app.Click(El("#once"));
        app.Click(El("#once"));
        app.Click(El("#link"));
        Note("modifiers");

        // Ordering of watchers, hooks and promise jobs after one change.
        app.Click(El("#order"));
        app.Pump(() => doc.GetElementById("order-log")!.TextContent!.Length > 0);
        Note("order");
        return seen;
    }
}
