using RecursiveAI.OneWebRuntime.Corpus;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MaterialApp;

namespace RecursiveAI.OneWebRuntime.Corpus.Entries;

/// <summary>The Material Web sample window, headless: the components from npm render the page, the window's input drives them, and C# drives them through the generated proxies.</summary>
public static class MaterialCorpus
{
    /// <summary>The shared tests of this entry; each gets a freshly mounted app.</summary>
    public static IReadOnlyList<CorpusCase> Cases { get; } =
    [
        new("C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values", C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values),
        new("The_tour_drives_the_components_with_real_input", The_tour_drives_the_components_with_real_input),
        new("The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500", The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500),
    ];

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    private static async Task C_sharp_drives_the_form_and_the_dialog_through_the_proxies_without_script_values(IAppDriver app)
    {
        var shell = ((MaterialApp.Shell)app.Shell!);

        // Text fields: typed properties, and the constraint validation of a form-associated element (minlength 3, required).
        var name = shell.Name.Proxy!;
        Expect.Equal("Name", name.Label);
        Expect.True(name.Required);
        Expect.False(name.ReportValidity());
        Expect.True(name.Validity.ValueMissing);
        name.Value = "Ada";
        await app.SettleAsync();
        Expect.True(name.ReportValidity());
        Expect.True(name.Validity.Valid);
        shell.Email.Proxy!.Value = "ada@example.org";

        // Select, checkbox, switch and slider.
        var colour = shell.Colour.Proxy!;
        Expect.Equal("green", colour.Value);
        colour.Value = "blue";
        await app.SettleAsync();
        Expect.Equal(2, colour.SelectedIndex);
        shell.Agree.Proxy!.Checked = true;
        shell.Notify.Proxy!.Selected = true;
        shell.Volume.Proxy!.Value = 70;
        await app.SettleAsync();

        // The same state through the DOM: the form's data holds what C# set.
        var form = new RecursiveAI.OneWebRuntime.Fetch.FormData((RecursiveAI.OneWebRuntime.Html.HTMLFormElement)app.Document.GetElementById("form")!);
        string data = string.Join("&", form.Select(e => e.Key + "=" + e.Value.Value));
        Expect.Equal("name=Ada&email=ada@example.org&colour=blue&agree=on&size=m&notify=on&volume=70", data);

        // The dialog: show() and close(returnValue) are Tasks; the component's own state follows.
        var dialog = shell.Dialog.Proxy!;
        Expect.False(dialog.Open);
        await app.AwaitAsync(dialog.Show());
        Expect.True(dialog.Open);
        await app.AwaitAsync(dialog.Close("ok"));
        Expect.False(dialog.Open);
        Expect.Equal("ok", dialog.ReturnValue);
    }

    private static async Task The_tour_drives_the_components_with_real_input(IAppDriver app)
    {
        IReadOnlyList<string> lines = await Tour.RunAsync(app);

        // A field's constraint as the user meets it: minlength fails at two characters, passes at three.
        Expect.False(Step(lines, "typed a short name")["name"]!["valid"]!.GetValue<bool>());
        Expect.True(Step(lines, "typed a valid name")["name"]!["valid"]!.GetValue<bool>());
        Expect.False(Step(lines, "typed a bad email")["email"]!["valid"]!.GetValue<bool>());

        // Choices, form association and the keyboard in a radio group.
        Expect.True(Step(lines, "checked agree")["agree"]!.GetValue<bool>());
        Expect.True(Step(lines, "switched notify")["notify"]!.GetValue<bool>());
        Expect.Contains("size=s", Step(lines, "chose size s")["formData"]!.GetValue<string>());
        Expect.Equal("md-radio#size-m", Step(lines, "ArrowDown in the radio group")["active"]!.GetValue<string>());
        Expect.True(Step(lines, "toggled the icon button")["fav"]!.GetValue<bool>());
        Expect.Equal(1, Step(lines, "clicked the second tab")["tab"]!.GetValue<int>());

        // The menu opens and closes by the app's handler; focus goes into it and returns to the button.
        Expect.True(Step(lines, "menu open")["menuOpen"]!.GetValue<bool>());
        Expect.Equal("md-outlined-button#menu-button>button#button", Step(lines, "menu item chosen")["active"]!.GetValue<string>());

        // The modal dialog moves focus to its first control when it opens.
        Expect.StartsWith("md-text-button#dialog-cancel", Step(lines, "dialog open")["active"]!.GetValue<string>());
        Expect.True(Step(lines, "dialog open")["dialogOpen"]!.GetValue<bool>());
        Expect.False(Step(lines, "dialog closed by Escape")["dialogOpen"]!.GetValue<bool>());
    }

    private static async Task The_roboto_faces_of_the_linked_style_sheets_are_in_document_fonts_and_the_title_uses_weight_500(IAppDriver app)
    {
        string Eval(string js) => app.Evaluate(js);
        Expect.Equal("2", Eval("document.fonts.size"));
        Expect.Equal("true", Eval("document.fonts.check('500 22px Roboto')"));
        Expect.Equal("500", Eval("getComputedStyle(document.querySelector('.title')).fontWeight"));
    }
}
