using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Dom;

namespace ShoelaceApp;

/// <summary>
/// Drives the page with the window's own input, the way a user would, and reports <c>window.__facts()</c> after each step as <c>label: json</c>.
/// The Chrome trace (<c>testdata/oracle/shoelace/trace.json</c>) performs the same steps.
/// </summary>
public static class Tour
{
    /// <summary>Runs the tour.</summary>
    /// <param name="app">The window.</param>
    /// <param name="capture">A folder to write PNGs of the window into at the steps the Chrome trace snapshots, or null.</param>
    /// <param name="echo">Called with each line as it is produced (so a step that fails still shows the ones before it).</param>
    /// <returns>One line per step.</returns>
    public static async Task<IReadOnlyList<string>> RunAsync(IAppDriver app, string? capture = null, Action<string>? echo = null)
    {
        var lines = new List<string>();
        async Task Step(string label)
        {
            await app.SettleAsync();
            lines.Add(label + ": " + app.Facts()!.ToJsonString());
            echo?.Invoke(lines[^1]);
            if (capture is not null)
            {
                Directory.CreateDirectory(capture);
                app.Capture(Path.Combine(capture, label + ".png"));
            }
        }
        Element El(string selector) => app.Document.QuerySelector(selector)!;

        // The icons are fetched after the components render; the page is mounted once they have drawn.
        await app.PumpAsync(() => { app.RunScript("window.__iconsFlag = window.__iconsReady();"); return app.Evaluate("window.__iconsFlag") == "true"; });
        await Step("mounted");

        // Fill the form with real input; the field's value reaches the form's data through ElementInternals.
        await app.ClickAsync(El("#sl-name"));
        await app.TypeAsync("Ada");
        await Step("typed-name");
        await app.ClickAsync(El("#sl-agree"));
        await Step("checked-agree");
        await app.ClickAsync(El("#sl-notify"));
        await Step("switched-notify");

        // The dialog: open it with a click, wait for the open animation, Escape closes it and focus returns to the button.
        await app.ClickAsync(El("#sl-open-dialog"));
        await app.PumpAsync(() => app.ShellLog.Contains("sl-after-show sl-dialog"));
        await Step("dialog-open");
        await app.PressAsync("Escape");
        // Shoelace fires sl-after-hide and then gives the focus back in a zero-delay timer, which may not have run yet: wait for the focus too.
        await app.PumpAsync(() => app.ShellLog.Contains("sl-after-hide sl-dialog") && app.Evaluate("document.activeElement.id") == "sl-open-dialog");
        await Step("dialog-closed");

        // The drawer is the dialog's sibling: another modal surface, opened by a click and dismissed by Escape.
        await app.ClickAsync(El("#sl-open-drawer"));
        await app.PumpAsync(() => app.ShellLog.Contains("sl-after-show sl-drawer"));
        await Step("drawer-open");
        await app.PressAsync("Escape");
        // The same late focus: left to run after the next click, it would take the keyboard away from the menu.
        await app.PumpAsync(() => app.ShellLog.Contains("sl-after-hide sl-drawer") && app.Evaluate("document.activeElement.id") == "sl-open-drawer");
        await Step("drawer-closed");

        // The dropdown menu with the keyboard: click opens it, ArrowDown moves to the first item, Enter selects it and closes the menu.
        await app.ClickAsync(El("#sl-menu-trigger"));
        await app.PumpAsync(() => app.Facts()!["dropdownOpen"]!.GetValue<bool>());
        await Step("menu-open");
        await app.PressAsync("ArrowDown");
        await Step("menu-down");
        await app.PressAsync("Enter");
        await Step("menu-selected");

        // Tabs and details.
        await app.ClickAsync(El("sl-tab[panel=two]"));
        await Step("tab-two");
        await app.PressAsync("ArrowLeft");
        await Step("tab-arrow-left");
        await app.ClickAsync(El("#sl-details"));
        await Step("details-toggled");

        // The tree: clicking an item selects it, ArrowRight expands it.
        await app.ClickAsync(El("#sl-tree-a"));
        await Step("tree-selected");
        await app.PressAsync("ArrowRight");
        await Step("tree-expanded");

        // The tooltip opens when the pointer rests on its target.
        await app.HoverAsync(El("#sl-tip-target"));
        await app.PumpAsync(() => app.Facts()!["tooltipOpen"]!.GetValue<bool>());
        await Step("tooltip-open");
        // Moving the pointer away closes it again.
        await app.HoverAsync(El("#status"));
        await app.PumpAsync(() => !app.Facts()!["tooltipOpen"]!.GetValue<bool>());
        await Step("tooltip-closed");
        return lines;
    }
}
