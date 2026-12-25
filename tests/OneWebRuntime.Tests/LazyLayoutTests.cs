using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Reads and writes that need no layout leave the document's pending edits to the next rendering update.</summary>
public sealed class LazyLayoutTests
{
    [Theory]
    [InlineData("<input id='f'>")]
    [InlineData("<textarea id='f'></textarea>")]
    public void A_hundred_values_set_by_script_and_read_scroll_positions_lay_nothing_out(string field)
    {
        var env = new InputEnv("<!doctype html><body>" + field + "<ul id='list'></ul>");
        var f = env.Id("f");
        int before = env.Env.Factory.Current!.Page.Generation;
        env.Env.Task(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                env.Id("list").AppendChild(env.Document.CreateElement("li"));
                Set(f, "value " + i);
                Assert.Equal(0, env.Env.Window.ScrollY);
                Assert.Equal((uint)Value(f).Length, SelectionStart(f));
            }
            Assert.True(env.Env.Factory.Current!.Page.HasPendingChanges);
            Assert.Equal(before, env.Env.Factory.Current!.Page.Generation);
        });
        // What the user types next goes after the value script set.
        env.Do(i => i.Click(f));
        env.Do(i => i.PressKey("End"));
        env.Do(i => i.TypeText("!"));
        Assert.Equal("value 99!", Value(f));
    }

    [Fact]
    public void A_value_set_on_the_focused_field_is_there_for_the_next_key_with_the_caret_at_its_end()
    {
        var env = new InputEnv("<!doctype html><body><input id='f' value='abc'>");
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        env.Env.Task(() => Set(f, "hello"));
        env.Do(i => i.TypeText("x"));
        Assert.Equal("hellox", Value(f));
    }

    [Theory]
    [InlineData("keydown")]
    [InlineData("keypress")]
    [InlineData("beforeinput")]
    public void A_value_set_while_a_key_is_dispatched_is_what_the_key_edits(string type)
    {
        var env = new InputEnv("<!doctype html><body><input id='f'>");
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        env.Do(i => i.TypeText("old"));
        bool done = false;
        f.On(type, _ =>
        {
            if (!done)
            {
                done = true;
                Set(f, "");
            }
        });
        env.Do(i => i.TypeText("n"));
        Assert.Equal("n", Value(f));
    }

    [Fact]
    public void An_input_listener_that_rewrites_the_value_leaves_the_caret_at_the_end()
    {
        var env = new InputEnv("<!doctype html><body><input id='f'>");
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        f.On("input", _ => Set(f, Value(f).ToUpperInvariant()));
        env.Do(i => i.TypeText("abc"));
        Assert.Equal(("ABC", 3u), (Value(f), SelectionStart(f)));
    }

    [Theory]
    [InlineData("<input id='f' value='hello'>")]
    [InlineData("<textarea id='f'>hello</textarea>")]
    public void A_value_cleared_and_set_back_leaves_the_caret_at_the_end(string field)
    {
        var env = new InputEnv("<!doctype html><body>" + field);
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        env.Do(i => i.PressKey("Home"));
        env.Env.Task(() =>
        {
            string value = Value(f);
            Set(f, "");
            Set(f, value);
            Assert.Equal(5u, SelectionStart(f));
        });
        env.Do(i => i.TypeText("X"));
        Assert.Equal("helloX", Value(f));
    }

    [Fact]
    public void A_value_set_again_unchanged_leaves_the_caret_where_it_is()
    {
        var env = new InputEnv("<!doctype html><body><input id='f' value='hello'>");
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        env.Do(i => i.PressKey("Home"));
        env.Env.Task(() => Set(f, "hello"));
        env.Do(i => i.TypeText("X"));
        Assert.Equal("Xhello", Value(f));
    }

    [Fact]
    public void A_value_with_carriage_returns_set_on_a_textarea_is_edited_with_line_feeds()
    {
        var env = new InputEnv("<!doctype html><body><textarea id='f'></textarea>");
        var f = env.Id("f");
        env.Do(i => i.Click(f));
        env.Env.Task(() => Set(f, "a\r\nb"));
        env.Do(i => i.TypeText("x"));
        Assert.Equal(("a\nbx", 4u), (Value(f), SelectionStart(f)));
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("keyup")]
    public void A_value_set_by_a_listener_is_what_the_next_key_edits(string type)
    {
        var env = new InputEnv("<!doctype html><body><input id='f'>");
        var f = env.Id("f");
        bool done = false;
        f.On(type, _ =>
        {
            if (!done)
            {
                done = true;
                Set(f, "12-");
            }
        });
        env.Do(i => i.Click(f));
        env.Do(i => i.TypeText("a"));
        env.Do(i => i.TypeText("b"));
        Assert.Equal(type == "focus" ? "12-ab" : "12-b", Value(f));
    }

    private static void Set(Element field, string value)
    {
        if (field is HTMLInputElement input)
        {
            input.Value = value;
        }
        else
        {
            ((HTMLTextAreaElement)field).Value = value;
        }
    }

    private static string Value(Element field) => field is HTMLInputElement input ? input.Value : ((HTMLTextAreaElement)field).Value;

    private static uint SelectionStart(Element field) => field is HTMLInputElement input ? input.SelectionStart!.Value : ((HTMLTextAreaElement)field).SelectionStart;
}
