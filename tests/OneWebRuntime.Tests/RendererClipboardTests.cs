using System.Collections.Generic;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;
using ClipboardEvent = RecursiveAI.OneWebRuntime.Clipboard.ClipboardEvent;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>The clipboard events the renderer raises as it edits, as scripts and C# listeners get them.</summary>
public sealed class RendererClipboardTests
{
    private sealed class Clipboard : ITextClipboard
    {
        public string? Text { get; set; }

        public string? GetText() => Text;

        public void SetText(string value) => Text = value;
    }

    [Fact]
    public void Each_copy_cut_and_paste_has_its_own_clipboardData_which_is_empty_once_it_is_over()
    {
        var env = new InputEnv("<!doctype html><input id=i value=abc style='position:absolute;left:0;top:0;width:200px;height:30px'>");
        var clipboard = new Clipboard();
        ((OneRenderLayoutProvider)env.Env.Factory.Current!).Page.Clipboard = clipboard;
        var kept = new List<ClipboardEvent>();
        var heard = new List<string>();
        string? own = null;
        foreach (string type in (string[])["copy", "cut", "paste"])
        {
            env.Id("i").On(type, e =>
            {
                var c = (ClipboardEvent)e;
                kept.Add(c);
                heard.Add(c.Type + ":" + c.ClipboardData!.GetData("text/plain"));
                c.ClipboardData.SetData("text/plain", own ?? "ignored");
                if (own is not null)
                {
                    c.PreventDefault();
                }
            });
        }

        env.Do(i => i.ClickAt(10, 10));
        env.Do(i => i.PressKey("a", InputModifiers.Control));
        env.Do(i => i.PressKey("c", InputModifiers.Control));
        Assert.Equal("abc", clipboard.Text);
        env.Do(i => i.PressKey("v", InputModifiers.Control));
        own = "mine";
        env.Do(i => i.PressKey("a", InputModifiers.Control));
        env.Do(i => i.PressKey("x", InputModifiers.Control));
        Assert.Equal("mine", clipboard.Text);
        env.Do(i => i.PressKey("c", InputModifiers.Control));

        Assert.Equal(["copy:", "paste:abc", "cut:", "copy:"], heard);
        Assert.Equal(["copy", "paste", "cut", "copy"], kept.ConvertAll(e => e.Type));
        Assert.All(kept, e =>
        {
            Assert.Empty(e.ClipboardData!.Types);
            e.ClipboardData.SetData("text/plain", "late");
            Assert.Equal("", e.ClipboardData.GetData("text/plain"));
        });
    }
}
