using System;
using System.Linq;
using System.Text.Json.Nodes;
using ShoelaceApp;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Shoelace and Web Awesome sample window, headless: components from npm in OneUI markup, driven with real input and from C# through the generated proxies.</summary>
public sealed class ShoelaceAppTests
{
    private static ShoelaceAppHost Start()
    {
        var app = ShoelaceAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    private static JsonNode Step(System.Collections.Generic.IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void The_tour_fills_the_form_with_real_input_and_the_dialog_returns_focus()
    {
        using var app = Start();
        var lines = Tour.Run(app);

        // Form-associated custom elements: the field's value is in the form's data (ElementInternals.setFormValue).
        JsonNode typed = Step(lines, "typed-name");
        Assert.Equal("Ada", typed["slForm"]!["name"]!.GetValue<string>());
        Assert.Equal("sl-input#sl-name > input#input", typed["focus"]!.GetValue<string>());
        Assert.True(typed["slName"]!["valid"]!.GetValue<bool>());
        Assert.Equal("yes", Step(lines, "checked-agree")["slForm"]!["agree"]!.GetValue<string>());
        Assert.Equal("on", Step(lines, "switched-notify")["slForm"]!["notify"]!.GetValue<string>());

        // The dialog opens through Web Animations (finish events), traps focus inside, and closing it gives focus back to its opener.
        Assert.True(Step(lines, "dialog-open")["dialogOpen"]!.GetValue<bool>());
        JsonNode closed = Step(lines, "dialog-closed");
        Assert.False(closed["dialogOpen"]!.GetValue<bool>());
        Assert.Equal("sl-button#sl-open-dialog > button", closed["focus"]!.GetValue<string>());

        // The drawer is the dialog's sibling; the menu answers the keyboard; the tree expands with ArrowRight; the tooltip follows the pointer.
        Assert.True(Step(lines, "drawer-open")["drawerOpen"]!.GetValue<bool>());
        Assert.False(Step(lines, "drawer-closed")["drawerOpen"]!.GetValue<bool>());
        Assert.True(Step(lines, "menu-open")["dropdownOpen"]!.GetValue<bool>());
        JsonNode picked = Step(lines, "menu-selected");
        Assert.Equal("cut", picked["menuSelected"]!.GetValue<string>());
        Assert.False(picked["dropdownOpen"]!.GetValue<bool>());
        Assert.True(Step(lines, "tree-expanded")["treeExpanded"]!.GetValue<bool>());
        Assert.True(Step(lines, "tooltip-open")["tooltipOpen"]!.GetValue<bool>());
        Assert.False(Step(lines, "tooltip-closed")["tooltipOpen"]!.GetValue<bool>());

        Assert.Equal("two", Step(lines, "tab-two")["tab"]!.GetValue<string>());
        Assert.Equal("one", Step(lines, "tab-arrow-left")["tab"]!.GetValue<string>());
        Assert.True(Step(lines, "details-toggled")["detailsOpen"]!.GetValue<bool>());

        // Both libraries' elements are defined and form-associated.
        Assert.Equal("one", Step(lines, "mounted")["waTab"]!.GetValue<string>());
    }

    [Fact]
    public void C_sharp_drives_the_form_and_the_dialog_through_the_proxies()
    {
        using var app = Start();
        ShoelaceApp.Shoelace.SlInput name = app.Shell.Name.Proxy;

        // A required field is invalid until it has a value; both are read and written as typed members.
        Assert.True(name.Required);
        Assert.False(name.CheckValidity());
        name.Value = "Grace";
        app.Settle();
        Assert.True(name.CheckValidity());
        Assert.Equal("Grace", app.Facts()!["slForm"]!["name"]!.GetValue<string>());

        // Show() and Hide() are tasks that complete when the library's animations finish.
        ShoelaceApp.Shoelace.SlDialog dialog = app.Shell.Dialog.Proxy;
        app.Await(dialog.Show());
        Assert.True(dialog.Open);
        app.Await(dialog.Hide());
        Assert.False(dialog.Open);

        ShoelaceApp.Shoelace.SlTabGroup tabs = app.Shell.Tabs.Proxy;
        tabs.Show("two");
        app.Settle();
        Assert.Equal("two", app.Web.Document.QuerySelector("sl-tab[active]")!.GetAttribute("panel"));

        // The same object script sees: the proxy is the element the document returns.
        Assert.Same(name, app.Web.Document.GetElementById("sl-name"));
    }
}
