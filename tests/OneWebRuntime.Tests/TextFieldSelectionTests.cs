using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Script reads the selection the user makes with the keys in a text field (HTML §4.10.20); the values are those observed in Chrome.</summary>
public sealed class TextFieldSelectionTests
{
    private const InputModifiers Ctrl = InputModifiers.Control;
    private const InputModifiers Shift = InputModifiers.Shift;

    private static readonly (string Key, InputModifiers Modifiers, string Selection)[] s_steps =
    [
        ("a", Ctrl, "0 N forward select"),
        ("ArrowLeft", default, "0 0 forward"),
        ("End", default, "E E forward"),
        ("Home", Shift, "0 E backward select"),
        ("ArrowRight", Shift, "1 E backward select"),
        ("ArrowLeft", default, "1 1 forward"),
        ("ArrowRight", Shift, "1 2 forward select"),
        ("ArrowLeft", Shift, "1 1 forward"),
        ("ArrowLeft", Shift, "0 1 backward select"),
        ("End", Shift, "1 E forward select"),
        ("ArrowRight", default, "E E forward"),
    ];

    [Theory]
    [InlineData("<input id='f' value='alpha'>", 5, 5)]
    [InlineData("<input id='f' type='password' value='secret'>", 6, 6)]
    [InlineData("<textarea id='f' style='width:300px;height:80px'>one two\nthree four</textarea>", 7, 18)]
    public void The_keys_move_the_selection_script_reads(string field, int lineEnd, int length) => Run(new InputEnv("<!doctype html><body>" + field), null, lineEnd, length);

    [Fact]
    public void A_field_in_a_shadow_tree_reports_its_selection_to_its_own_listeners() => Run(new InputEnv("<!doctype html><body><div id='host'></div>"), "<input id='f' value='alpha'>", 5, 5);

    private static void Run(InputEnv env, string? shadow, int lineEnd, int length)
    {
        Element field;
        if (shadow is null)
        {
            field = env.Id("f");
        }
        else
        {
            ShadowRoot root = env.Id("host").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
            root.InnerHTML = shadow;
            field = root.GetElementById("f")!;
        }

        var seen = new List<string>();
        field.On("select", _ => seen.Add("select " + Read(field)));
        env.Do(i => i.Click(field));
        // Ctrl+A over the whole value first; in a textarea the line-wise keys then work within the first line.
        foreach ((string key, InputModifiers modifiers, string expected) in s_steps)
        {
            seen.Clear();
            env.Do(i => i.PressKey(key, modifiers));
            string want = expected.Replace("N", length.ToString(), System.StringComparison.Ordinal).Replace("E", lineEnd.ToString(), System.StringComparison.Ordinal);
            bool selects = want.EndsWith(" select", System.StringComparison.Ordinal);
            string state = selects ? want[..^" select".Length] : want;
            Assert.Equal((key, modifiers, state), (key, modifiers, Read(field)));
            Assert.Equal(selects ? ["select " + state] : [], seen);
        }
    }

    private static string Read(Element field) => field is HTMLInputElement input
        ? input.SelectionStart + " " + input.SelectionEnd + " " + input.SelectionDirection
        : ((HTMLTextAreaElement)field).SelectionStart + " " + ((HTMLTextAreaElement)field).SelectionEnd + " " + ((HTMLTextAreaElement)field).SelectionDirection;
}
