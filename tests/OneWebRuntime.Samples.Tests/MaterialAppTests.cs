using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MaterialApp;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Material Web sample window, headless: the components from npm render the page, the window's input drives them, and C# drives them through the generated proxies.</summary>
public sealed class MaterialAppTests
{
    private static MaterialAppHost Start()
    {
        var app = MaterialAppHost.Start(headless: true);
        app.Mount();
        return app;
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values()
    {
        using var app = Start();
        var shell = app.Shell;

        // Text fields: typed properties, and the constraint validation of a form-associated element (minlength 3, required).
        var name = shell.Name.Proxy!;
        Assert.Equal("Name", name.Label);
        Assert.True(name.Required);
        Assert.False(name.ReportValidity());
        Assert.True(name.Validity.ValueMissing);
        name.Value = "Ada";
        app.Settle();
        Assert.True(name.ReportValidity());
        Assert.True(name.Validity.Valid);
        shell.Email.Proxy!.Value = "ada@example.org";

        // Select, checkbox, switch and slider.
        var colour = shell.Colour.Proxy!;
        Assert.Equal("green", colour.Value);
        colour.Value = "blue";
        app.Settle();
        Assert.Equal(2, colour.SelectedIndex);
        shell.Agree.Proxy!.Checked = true;
        shell.Notify.Proxy!.Selected = true;
        shell.Volume.Proxy!.Value = 70;
        app.Settle();

        // The same state through the DOM: the form's data holds what C# set.
        var form = new RecursiveAI.OneWebRuntime.Fetch.FormData((RecursiveAI.OneWebRuntime.Html.HTMLFormElement)app.Web.Document.GetElementById("form")!);
        string data = string.Join("&", form.Select(e => e.Key + "=" + e.Value.Value));
        Assert.Equal("name=Ada&email=ada@example.org&colour=blue&agree=on&size=m&notify=on&volume=70", data);

        // The dialog: show() and close(returnValue) are Tasks; the component's own state follows.
        var dialog = shell.Dialog.Proxy!;
        Assert.False(dialog.Open);
        app.Await(dialog.Show());
        Assert.True(dialog.Open);
        app.Await(dialog.Close("ok"));
        Assert.False(dialog.Open);
        Assert.Equal("ok", dialog.ReturnValue);
    }

    [Fact]
    public void The_tour_drives_the_components_with_real_input()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // A field's constraint as the user meets it: minlength fails at two characters, passes at three.
        Assert.False(Step(lines, "typed a short name")["name"]!["valid"]!.GetValue<bool>());
        Assert.True(Step(lines, "typed a valid name")["name"]!["valid"]!.GetValue<bool>());
        Assert.False(Step(lines, "typed a bad email")["email"]!["valid"]!.GetValue<bool>());

        // Choices, form association and the keyboard in a radio group.
        Assert.True(Step(lines, "checked agree")["agree"]!.GetValue<bool>());
        Assert.True(Step(lines, "switched notify")["notify"]!.GetValue<bool>());
        Assert.Contains("size=s", Step(lines, "chose size s")["formData"]!.GetValue<string>());
        Assert.Equal("md-radio#size-m", Step(lines, "ArrowDown in the radio group")["active"]!.GetValue<string>());
        Assert.True(Step(lines, "toggled the icon button")["fav"]!.GetValue<bool>());
        Assert.Equal(1, Step(lines, "clicked the second tab")["tab"]!.GetValue<int>());

        // The menu opens and closes by the app's handler; focus goes into it and returns to the button.
        Assert.True(Step(lines, "menu open")["menuOpen"]!.GetValue<bool>());
        Assert.Equal("md-outlined-button#menu-button>button#button", Step(lines, "menu item chosen")["active"]!.GetValue<string>());

        // The modal dialog moves focus to its first control when it opens.
        Assert.StartsWith("md-text-button#dialog-cancel", Step(lines, "dialog open")["active"]!.GetValue<string>());
        Assert.True(Step(lines, "dialog open")["dialogOpen"]!.GetValue<bool>());
        Assert.False(Step(lines, "dialog closed by Escape")["dialogOpen"]!.GetValue<bool>());
    }

    [Fact(Skip = "OneApp makes the window's page without HtmlPageOptions.StylesheetBytes, so link style sheets and the fonts they declare never reach the renderer (document.fonts is empty, Roboto 500 is not used).")]
    public void The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500()
    {
        using var app = Start();
        string Eval(string js) => app.Web.Script.Engine.ToDisplayString(app.Web.Script.Engine.Evaluate(js));
        Assert.Equal("2", Eval("document.fonts.size"));
        Assert.Equal("true", Eval("document.fonts.check('500 22px Roboto')"));
        Assert.Equal("500", Eval("getComputedStyle(document.querySelector('.title')).fontWeight"));
    }
}
