using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Html;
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
}
