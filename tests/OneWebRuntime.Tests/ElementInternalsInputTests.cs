using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Form-associated custom elements in constraint validation as the renderer sees them (HTML §4.13.7.4 <c>setValidity</c>, §4.10.21.3 interactively
/// validating the constraints), the click that keyboard activation and <c>click()</c> fire (HTML "fire a synthetic pointer event"),
/// and <c>document.execCommand</c> in an editing host.
/// </summary>
public sealed class ElementInternalsInputTests
{
    private const string FaceScript = """
        class XField extends HTMLElement {
          static formAssociated = true;
          constructor() { super(); this.internals = this.attachInternals(); this.tabIndex = 0; }
        }
        customElements.define('x-field', XField);
        """;

    private static void Script(InputEnv env, string source)
    {
        env.Env.Task(() => env.Env.Page.RunClassicScript(source, "test.js"));
        env.Env.Frame();
    }

    private static InputEnv FaceForm()
    {
        var env = new InputEnv("<!doctype html><body style='margin:0'><form id=f><input id=name name=name value=ok><x-field id=face name=face></x-field><button id=go>Go</button></form></body>");
        Script(env, FaceScript);
        return env;
    }

    [Fact]
    public void A_form_associated_element_is_invalid_for_style_and_the_form_after_set_validity()
    {
        InputEnv env = FaceForm();
        Script(env, "document.getElementById('face').internals.setValidity({valueMissing:true}, 'needed');");
        Element face = env.Id("face");
        Assert.True(face.Matches(":invalid"));
        Assert.False(face.Matches(":valid"));
        Assert.True(env.Id("f").Matches(":invalid"));

        Script(env, "document.getElementById('face').internals.setValidity({});");
        Assert.True(face.Matches(":valid"));
        Assert.True(env.Id("f").Matches(":valid"));
    }

    [Fact]
    public void Submitting_with_an_invalid_form_associated_element_focuses_it_and_fires_invalid_instead_of_submit()
    {
        InputEnv env = FaceForm();
        Script(env, "document.getElementById('face').internals.setValidity({valueMissing:true}, 'needed');");
        var log = new List<string>();
        env.Document.On("invalid", e => log.Add("invalid@" + ((Element)e.Target!).Id), new AddEventListenerOptions { Capture = true });
        env.Id("f").On("submit", e => { log.Add("submit"); e.PreventDefault(); });

        env.Do(_ => ((HTMLFormElement)env.Id("f")).RequestSubmit(env.Id("go") as HTMLElement));
        // HTML §4.10.21.3: the first invalid control in tree order is focused, and no submit event follows.
        Assert.Equal(["invalid@face"], log);
        Assert.Same(env.Id("face"), env.Document.ActiveElement);

        Script(env, "document.getElementById('face').internals.setValidity({});");
        log.Clear();
        env.Do(_ => ((HTMLFormElement)env.Id("f")).RequestSubmit(env.Id("go") as HTMLElement));
        Assert.Equal(["submit"], log);
    }

    [Fact]
    public void Clicking_submit_with_an_invalid_form_associated_element_fires_invalid_in_tree_order_and_focuses_the_first()
    {
        var env = new InputEnv("<!doctype html><body style='margin:0'><form id=f><input id=r required><x-field id=face name=face></x-field><button id=go>Go</button></form></body>");
        Script(env, FaceScript);
        Script(env, "document.getElementById('face').internals.setValidity({valueMissing:true}, 'needed');");
        var log = new List<string>();
        env.Document.On("invalid", e => log.Add("invalid@" + ((Element)e.Target!).Id), new AddEventListenerOptions { Capture = true });
        env.Id("f").On("submit", e => { log.Add("submit"); e.PreventDefault(); });
        env.Do(i => i.Click(env.Id("go")));
        // The click path (the renderer's submit validation) agrees with requestSubmit(): every invalid control is told, in tree order, and no submit follows.
        Assert.Equal(["invalid@r", "invalid@face"], log);
        Assert.Same(env.Id("r"), env.Document.ActiveElement);

        env.Do(i => i.Click(env.Id("r")));
        env.Do(i => i.TypeText("v"));
        log.Clear();
        env.Do(i => i.Click(env.Id("go")));
        Assert.Equal(["invalid@face"], log);
        Assert.Same(env.Id("face"), env.Document.ActiveElement);
    }

    [Fact]
    public void Keyboard_activation_and_click_fire_a_synthetic_pointer_event()
    {
        var env = new InputEnv("<!doctype html><body><button id=b>b</button></body>");
        HTMLElement b = (HTMLElement)env.Id("b");
        var seen = new List<string>();
        b.On("click", ev =>
        {
            var p = Assert.IsAssignableFrom<PointerEvent>(ev);
            seen.Add($"{((Element)ev.Target!).Id} id={p.PointerId} type='{p.PointerType}' primary={p.IsPrimary} trusted={ev.IsTrusted}");
        });
        b.Focus();
        env.Do(i => i.PressKey("Enter"));
        env.Do(i => i.PressKey(" "));
        env.Do(_ => b.Click());
        Assert.Equal(3, seen.Count);
        // Pointer id -1, an empty type and not primary, as the HTML Standard's synthetic pointer event has (observed the same in Chrome 156).
        Assert.All(seen, s => Assert.StartsWith("b id=-1 type='' primary=False", s));
        Assert.EndsWith("trusted=True", seen[0]);
        Assert.EndsWith("trusted=False", seen[2]);
    }

    [Fact]
    public void ExecCommand_inserts_text_and_undo_redo_fire_history_input_events()
    {
        var env = new InputEnv("<!doctype html><body style='margin:0'><div id='ed' contenteditable='true' style='white-space:pre-wrap;width:300px'>abc</div></body>");
        Element ed = env.Id("ed");
        env.Do(i => i.Click(ed));
        env.Document.GetSelection()!.Collapse(ed.FirstChild, 3);
        var log = new List<string>();
        ed.On("beforeinput", e => log.Add("beforeinput " + ((InputEvent)e).InputType));
        ed.On("input", e => log.Add("input " + ((InputEvent)e).InputType + " " + ed.TextContent));
        bool inserted = false, undone = false, redone = false, unknown = true;
        env.Do(_ =>
        {
            inserted = env.Document.ExecCommand("insertText", false, "XY");
            undone = env.Document.ExecCommand("undo");
            redone = env.Document.ExecCommand("redo");
            unknown = env.Document.ExecCommand("foreColor", false, "red");
        });
        Assert.True(inserted);
        Assert.True(undone);
        Assert.True(redone);
        Assert.False(unknown);
        Assert.Equal(
            ["beforeinput insertText", "input insertText abcXY", "beforeinput historyUndo", "input historyUndo abc", "beforeinput historyRedo", "input historyRedo abcXY"],
            log);
    }

    [Fact]
    public void Typing_continues_after_script_replaces_the_text_node_the_caret_was_in()
    {
        var env = new InputEnv("<!doctype html><body style='margin:0'><div id='ed' contenteditable='true' style='white-space:pre;width:300px'><div id=line>x</div></div></body>");
        Element ed = env.Id("ed");
        env.Do(i => i.Click(ed));
        Selection sel = env.Document.GetSelection()!;
        env.Do(_ => sel.Collapse(env.Id("line").FirstChild, 1));
        env.Do(i => i.TypeText("a"));
        Assert.Equal("xa", ed.TextContent);
        // An editor re-rendering its line: the node under the caret goes, the platform's selection moves to the parent (DOM live range removal
        // steps) and the script does not set it again. The renderer must be told where the caret is before the next key.
        env.Do(_ => env.Id("line").InnerHTML = "<span>xa</span>");
        var log = new List<string>();
        ed.On("beforeinput", e => log.Add(((InputEvent)e).InputType));
        env.Do(i => i.TypeText("b"));
        Assert.Equal(["insertText"], log);
        Assert.Equal(3, ed.TextContent!.Length);
    }
}
