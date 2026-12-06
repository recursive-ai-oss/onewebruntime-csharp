using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Linq;
using System.Text.Json.Nodes;
using ShoelaceApp;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The Shoelace and Web Awesome sample window, headless: components from npm in OneUI markup, driven with real input and from C# through the generated proxies.</summary>
public static class ShoelaceCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus", The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus),
        new("C_sharp_drives_the_form_and_the_dialog_through_the_proxies", C_sharp_drives_the_form_and_the_dialog_through_the_proxies),
    ];

    private static JsonNode Step(System.Collections.Generic.IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static async Task The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus(IAppDriver app)
    {
        var lines = await Tour.RunAsync(app);

        // Form-associated custom elements: the field's value is in the form's data (ElementInternals.setFormValue).
        JsonNode typed = Step(lines, "typed-name");
        Expect.Equal("Ada", typed["slForm"]!["name"]!.GetValue<string>());
        Expect.Equal("sl-input#sl-name > input#input", typed["focus"]!.GetValue<string>());
        Expect.True(typed["slName"]!["valid"]!.GetValue<bool>());
        JsonNode agreed = Step(lines, "checked-agree")["slForm"]!;
        Expect.Equal("yes", agreed["agree"]?.GetValue<string>() ?? "agree is not in the form data: " + agreed.ToJsonString());
        Expect.Equal("on", Step(lines, "switched-notify")["slForm"]!["notify"]!.GetValue<string>());

        // The dialog opens through Web Animations (finish events), traps focus inside, and closing it gives focus back to its opener.
        Expect.True(Step(lines, "dialog-open")["dialogOpen"]!.GetValue<bool>());
        JsonNode closed = Step(lines, "dialog-closed");
        Expect.False(closed["dialogOpen"]!.GetValue<bool>());
        Expect.Equal("sl-button#sl-open-dialog > button", closed["focus"]!.GetValue<string>());

        // The drawer is the dialog's sibling; the menu answers the keyboard; the tree expands with ArrowRight; the tooltip follows the pointer.
        Expect.True(Step(lines, "drawer-open")["drawerOpen"]!.GetValue<bool>());
        Expect.False(Step(lines, "drawer-closed")["drawerOpen"]!.GetValue<bool>());
        Expect.True(Step(lines, "menu-open")["dropdownOpen"]!.GetValue<bool>());
        JsonNode picked = Step(lines, "menu-selected");
        Expect.Equal("cut", picked["menuSelected"]!.GetValue<string>());
        Expect.False(picked["dropdownOpen"]!.GetValue<bool>());
        Expect.True(Step(lines, "tree-expanded")["treeExpanded"]!.GetValue<bool>());
        Expect.True(Step(lines, "tooltip-open")["tooltipOpen"]!.GetValue<bool>());
        Expect.False(Step(lines, "tooltip-closed")["tooltipOpen"]!.GetValue<bool>());

        Expect.Equal("two", Step(lines, "tab-two")["tab"]!.GetValue<string>());
        Expect.Equal("one", Step(lines, "tab-arrow-left")["tab"]!.GetValue<string>());
        Expect.True(Step(lines, "details-toggled")["detailsOpen"]!.GetValue<bool>());

        // Both libraries' elements are defined and form-associated.
        Expect.Equal("one", Step(lines, "mounted")["waTab"]!.GetValue<string>());
    }

    private static async Task C_sharp_drives_the_form_and_the_dialog_through_the_proxies(IAppDriver app)
    {
        ShoelaceApp.Shoelace.SlInput name = ((ShoelaceApp.Shell)app.Shell!).Name.Proxy;

        // A required field is invalid until it has a value; both are read and written as typed members.
        Expect.True(name.Required);
        Expect.False(name.CheckValidity());
        name.Value = "Grace";
        await app.SettleAsync();
        Expect.True(name.CheckValidity());
        Expect.Equal("Grace", app.Facts()!["slForm"]!["name"]!.GetValue<string>());

        // Show() and Hide() are tasks that complete when the library's animations finish.
        ShoelaceApp.Shoelace.SlDialog dialog = ((ShoelaceApp.Shell)app.Shell!).Dialog.Proxy;
        await app.AwaitAsync(dialog.Show());
        Expect.True(dialog.Open);
        await app.AwaitAsync(dialog.Hide());
        Expect.False(dialog.Open);

        ShoelaceApp.Shoelace.SlTabGroup tabs = ((ShoelaceApp.Shell)app.Shell!).Tabs.Proxy;
        tabs.Show("two");
        await app.SettleAsync();
        Expect.Equal("two", app.Document.QuerySelector("sl-tab[active]")!.GetAttribute("panel"));

        // The same object script sees: the proxy is the element the document returns.
        Expect.Same(name, app.Document.GetElementById("sl-name"));
    }
}
