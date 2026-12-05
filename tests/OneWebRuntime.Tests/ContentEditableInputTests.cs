using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>What an editor built on <c>contenteditable</c> needs from the platform: typed text that edits the DOM with <c>beforeinput</c> and <c>input</c> around it, and the selection it types at.</summary>
public sealed class ContentEditableInputTests
{
    private const string Page = "<!doctype html><body style='margin:0'><div id='ed' contenteditable='true' style='white-space:pre-wrap;width:300px'>abc</div><input id='f' value='field'><div id='plain'>x</div></body>";

    private static (InputEnv Env, Element Ed, Selection Selection) Start(string html = Page)
    {
        var env = new InputEnv(html);
        Element ed = env.Id("ed");
        env.Do(i => i.Click(ed));
        Selection selection = env.Document.GetSelection()!;
        // A script puts the caret where it wants it, as an editor does after reading its own state.
        selection.Collapse(ed.FirstChild, 1);
        return (env, ed, selection);
    }

    [Fact]
    public void Typing_into_an_editing_host_fires_beforeinput_edits_the_text_and_fires_input()
    {
        var (env, ed, selection) = Start();
        var log = new List<string>();
        foreach (string type in new[] { "keydown", "keypress", "beforeinput", "input", "keyup" })
        {
            string t = type;
            ed.On(t, e => log.Add(t + (e is InputEvent ie ? " " + ie.InputType + ":" + ie.Data + (ie.Cancelable ? " cancelable" : "") + " text=" + ed.TextContent : "")));
        }
        env.Do(i => i.TypeText("X"));
        Assert.Equal(["keydown", "keypress", "beforeinput insertText:X cancelable text=abc", "input insertText:X text=aXbc", "keyup"], log);
        Assert.Equal("aXbc", ed.TextContent);
        // The caret follows the inserted text, and the text node was edited in place (one node, as a browser does).
        Assert.Same(ed.FirstChild, selection.FocusNode);
        Assert.Equal(2u, selection.FocusOffset);
        Assert.Equal(1u, ed.ChildNodes.Length);
    }

    [Fact]
    public void A_canceled_beforeinput_leaves_the_text_and_fires_no_input()
    {
        var (env, ed, _) = Start();
        var seen = new List<string>();
        ed.On("beforeinput", e => { seen.Add("beforeinput"); e.PreventDefault(); });
        ed.On("input", _ => seen.Add("input"));
        env.Do(i => i.TypeText("X"));
        Assert.Equal(["beforeinput"], seen);
        Assert.Equal("abc", ed.TextContent);
    }

    [Fact]
    public void A_range_selection_is_replaced_and_a_prevented_keypress_inserts_nothing()
    {
        var (env, ed, selection) = Start();
        selection.SetBaseAndExtent(ed.FirstChild!, 0, ed.FirstChild!, 2);
        env.Do(i => i.TypeText("Z"));
        Assert.Equal("Zc", ed.TextContent);
        ed.On("keypress", e => e.PreventDefault());
        env.Do(i => i.TypeText("Q"));
        Assert.Equal("Zc", ed.TextContent);
    }

    [Fact]
    public void A_mutation_observer_sees_the_typed_text_as_character_data_and_the_placeholder_line_gives_way()
    {
        var (env, ed, selection) = Start("<!doctype html><body><div id='ed' contenteditable='true'><div id='line'><br></div></div></body>");
        Element line = env.Id("line");
        selection.Collapse(line, 0);
        var records = new List<string>();
        var observer = new MutationObserver((list, _) => { foreach (MutationRecord r in list) { records.Add(r.Type + ":" + r.Target.NodeName); } });
        observer.Observe(ed, new MutationObserverInit { ChildList = true, CharacterData = true, Subtree = true });
        env.Do(i => i.TypeText("hi"));
        Assert.Equal("hi", line.TextContent);
        Assert.Equal(0u, line.GetElementsByTagName("br").Length);
        Assert.Contains("characterData:#text", records);
        Assert.Contains("childList:DIV", records);
    }

    [Fact]
    public void A_keydown_listener_that_edits_and_measures_twice_does_not_break_the_key_that_follows()
    {
        // Each measurement after an edit commits the page; the renderer still holds the focused node of the numbering before them when it fires keypress.
        var (env, ed, _) = Start();
        Element body = env.Document.Body!;
        ed.On("keydown", (Event _) =>
        {
            for (int i = 0; i < 3; i++)
            {
                Element extra = env.Document.CreateElement("div");
                body.AppendChild(extra);
                DOMRect measured = extra.GetBoundingClientRect();
                Assert.NotNull(measured);
            }
        });
        env.Do(i => i.TypeText("X"));
        Assert.Equal("aXbc", ed.TextContent);
    }

    [Fact]
    public void Text_outside_an_editing_host_is_not_edited()
    {
        var (env, _, _) = Start();
        Element plain = env.Id("plain");
        env.Document.GetSelection()!.Collapse(plain.FirstChild, 0);
        env.Do(i => i.TypeText("Q"));
        Assert.Equal("x", plain.TextContent);
    }

    [Fact]
    public void Select_on_a_field_that_is_not_focused_focuses_it_and_selects_its_text()
    {
        var env = new InputEnv(Page);
        var field = (HTMLInputElement)env.Id("f");
        env.Do(_ => field.Select());
        Assert.Same(field, env.Document.ActiveElement);
        Assert.Equal(0u, field.SelectionStart);
        Assert.Equal(5u, field.SelectionEnd);
        env.Do(i => i.TypeText("n"));
        Assert.Equal("n", field.Value);
    }

    private sealed class MemoryClipboard : OneRender.Interaction.ITextClipboard
    {
        public string? Text { get; set; }

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    [Fact]
    public void Backspace_and_Delete_remove_a_character_with_beforeinput_and_input_of_their_type()
    {
        var (env, ed, selection) = Start();
        var types = new List<string>();
        ed.On("beforeinput", e => types.Add("before:" + ((InputEvent)e).InputType));
        ed.On("input", e => types.Add("input:" + ((InputEvent)e).InputType));
        env.Do(i => i.PressKey("Backspace"));
        Assert.Equal("bc", ed.TextContent);
        Assert.Equal(0u, selection.FocusOffset);
        env.Do(i => i.PressKey("Delete"));
        Assert.Equal("c", ed.TextContent);
        Assert.Equal(["before:deleteContentBackward", "input:deleteContentBackward", "before:deleteContentForward", "input:deleteContentForward"], types);
    }

    [Fact]
    public void Enter_splits_the_line_and_the_caret_follows_into_the_new_block()
    {
        var (env, ed, selection) = Start();
        string? type = null;
        ed.On("beforeinput", e => type = ((InputEvent)e).InputType);
        env.Do(i => i.PressKey("Enter"));
        Assert.Equal("insertParagraph", type);
        Assert.Equal("abc", ed.TextContent);
        Assert.True(ed.ChildNodes.Length >= 2, ed.InnerHTML);
        env.Do(i => i.TypeText("Z"));
        Assert.Contains("Zbc", ed.InnerHTML);
        Assert.NotNull(selection.FocusNode);
    }

    [Fact]
    public void Moving_the_caret_with_keys_is_seen_through_the_selection_api()
    {
        var (env, ed, selection) = Start();
        env.Do(i => i.PressKey("ArrowRight"));
        Assert.Same(ed.FirstChild, selection.FocusNode);
        Assert.Equal(2u, selection.FocusOffset);
        env.Do(i => i.PressKey("ArrowLeft", InputModifiers.Shift));
        Assert.Equal((2u, 1u), (selection.AnchorOffset, selection.FocusOffset));
        Assert.False(selection.IsCollapsed);
    }

    [Fact]
    public void A_script_that_moves_the_selection_in_beforeinput_is_obeyed_and_the_target_range_is_the_replaced_text()
    {
        var (env, ed, selection) = Start();
        selection.SetBaseAndExtent(ed.FirstChild!, 0, ed.FirstChild!, 2);
        StaticRange? target = null;
        ed.On("beforeinput", e => target = ((InputEvent)e).GetTargetRanges() is { Count: 1 } r ? r[0] : null);
        env.Do(i => i.TypeText("Z"));
        Assert.NotNull(target);
        Assert.Equal((0u, 2u), (target!.StartOffset, target.EndOffset));
        Assert.Equal("Zc", ed.TextContent);
    }

    [Fact]
    public void Paste_inserts_the_clipboard_text_and_a_composition_shows_its_preedit_in_the_host()
    {
        var (env, ed, selection) = Start();
        env.Env.Factory.Current!.Page.Clipboard = new MemoryClipboard { Text = "PQ" };
        string? type = null;
        ed.On("beforeinput", e => type = ((InputEvent)e).InputType);
        env.Do(i => i.PressKey("v", InputModifiers.Control));
        Assert.Equal("insertFromPaste", type);
        Assert.Equal("aPQbc", ed.TextContent);

        env.Do(i => i.BeginComposition());
        env.Do(i => i.UpdateComposition("ni"));
        Assert.True(env.Input.IsComposing);
        Assert.Equal("aPQnibc", ed.TextContent);
        env.Do(i => i.CommitComposition("你"));
        Assert.False(env.Input.IsComposing);
        Assert.Equal("aPQ你bc", ed.TextContent);
        Assert.NotNull(selection.FocusNode);
    }

    [Fact]
    public void One_selectionchange_follows_a_script_change_and_a_key_that_moves_the_caret()
    {
        var (env, ed, selection) = Start();
        env.Do(_ => { });
        int count = 0;
        env.Document.On("selectionchange", _ => count++);
        env.Do(_ => selection.Collapse(ed.FirstChild, 2));
        int afterScript = count;
        env.Do(i => i.PressKey("ArrowLeft"));
        Assert.Equal(1, afterScript);
        Assert.Equal(afterScript + 1, count);
    }
}
