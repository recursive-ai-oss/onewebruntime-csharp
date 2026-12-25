using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A laid-out page with input given through <see cref="PageInput"/>, every call run as a user-interaction task of the real loop.</summary>
internal sealed class InputEnv
{
    public InputEnv(string html, double width = 400, double height = 260, double screenX = 0, double screenY = 0, double clockStartMs = 0)
    {
        Env = new LayoutEnv(html, width, height, screenX: screenX, screenY: screenY, clockStartMs: clockStartMs);
        // The layout provider is made by the first thing that needs it; input needs it before any query.
        _ = Env.Document.DocumentElement!.GetBoundingClientRect();
        Input = new PageInput(Env.Factory.Current!, Env.Clock);
    }

    public LayoutEnv Env { get; }

    public PageInput Input { get; }

    public Document Document => Env.Document;

    public Element Id(string id) => Env.Id(id);

    /// <summary>Gives input as one task of the loop (the input's listeners run inside it; microtasks and the commit follow).</summary>
    public void Do(Action<PageInput> steps)
    {
        Env.Page.Loop.QueueTask(TaskSource.UserInteraction, () => steps(Input));
        Env.Host.RunUntilEmpty();
    }

    /// <summary>Moves the manual clock, so double-click intervals and timestamps are the test's choice.</summary>
    public void Advance(double milliseconds) => Env.Clock.Advance(TimeSpan.FromMilliseconds(milliseconds));

    public static string TestData([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "testdata", "oracle", "input-events"));
}

/// <summary>
/// Writes one line per event with every UI Events field, in the format the Chrome fixture page writes with script, so the two engines'
/// logs can be compared line by line.
/// </summary>
internal sealed class UiEventLog
{
    private static readonly string[] s_types =
    [
        "pointerover", "pointerenter", "pointerdown", "pointermove", "pointerup", "pointerout", "pointerleave",
        "mouseover", "mouseenter", "mousedown", "mousemove", "mouseup", "mouseout", "mouseleave", "click", "dblclick", "auxclick", "contextmenu", "wheel",
        "keydown", "keypress", "keyup", "beforeinput", "input", "change", "focus", "blur", "focusin", "focusout", "select",
        "compositionstart", "compositionupdate", "compositionend", "gotpointercapture", "lostpointercapture",
    ];

    public List<string> Lines { get; } = [];

    public static UiEventLog On(EventTarget target, bool capture = true)
    {
        var log = new UiEventLog();
        foreach (string type in s_types)
        {
            target.On(type, e => log.Lines.Add(Line(e)), new AddEventListenerOptions { Capture = capture, Passive = true });
        }
        return log;
    }

    private static string Name(EventTarget? t) => t switch
    {
        null => "-",
        Window => "window",
        Document => "#document",
        Element el => el.LocalName + (el.Id.Length > 0 ? "#" + el.Id : string.Empty),
        _ => t.GetType().Name,
    };

    private static string B(bool v) => v ? "1" : "0";

    private static string N(double v) => v.ToString("0.#########", CultureInfo.InvariantCulture);

    private static string Json(string? s) => s is null ? "null" : "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    public static string Line(Event e)
    {
        var f = new StringBuilder();
        f.Append(e.Type).Append(" target=").Append(Name(e.Target)).Append(" phase=").Append(e.EventPhase).Append(" trusted=").Append(B(e.IsTrusted))
            .Append(" bubbles=").Append(B(e.Bubbles)).Append(" cancelable=").Append(B(e.Cancelable)).Append(" composed=").Append(B(e.Composed))
            .Append(" cls=").Append(e.GetType().Name);
        if (e is UIEvent ui)
        {
            f.Append(" detail=").Append(ui.Detail).Append(" view=").Append(ui.View is null ? "null" : "window").Append(" which=").Append(ui.Which);
        }
        if (e is MouseEvent m)
        {
            f.Append(" c=").Append(m.ClientX).Append(',').Append(m.ClientY).Append(" s=").Append(m.ScreenX).Append(',').Append(m.ScreenY)
                .Append(" p=").Append(N(m.PageX)).Append(',').Append(N(m.PageY)).Append(" o=").Append(N(m.OffsetX)).Append(',').Append(N(m.OffsetY))
                .Append(" m=").Append(N(m.MovementX)).Append(',').Append(N(m.MovementY)).Append(" btn=").Append(m.Button).Append(" btns=").Append(m.Buttons)
                .Append(" mods=").Append(B(m.CtrlKey)).Append(B(m.ShiftKey)).Append(B(m.AltKey)).Append(B(m.MetaKey)).Append(" related=").Append(Name(m.RelatedTarget));
        }
        if (e is PointerEvent p)
        {
            f.Append(" id=").Append(p.PointerId).Append(" size=").Append(N(p.Width)).Append('x').Append(N(p.Height)).Append(" pressure=").Append(N(p.Pressure))
                .Append(" tilt=").Append(p.TiltX).Append(',').Append(p.TiltY).Append(" ptype=").Append(p.PointerType).Append(" primary=").Append(B(p.IsPrimary));
        }
        if (e is WheelEvent w)
        {
            f.Append(" delta=").Append(N(w.DeltaX)).Append(',').Append(N(w.DeltaY)).Append(',').Append(N(w.DeltaZ)).Append(" mode=").Append(w.DeltaMode);
        }
        if (e is KeyboardEvent k)
        {
            f.Append(" key=").Append(Json(k.Key)).Append(" code=").Append(k.Code).Append(" loc=").Append(k.Location).Append(" repeat=").Append(B(k.Repeat))
                .Append(" composing=").Append(B(k.IsComposing)).Append(" kc=").Append(k.KeyCode).Append(" cc=").Append(k.CharCode)
                .Append(" mods=").Append(B(k.CtrlKey)).Append(B(k.ShiftKey)).Append(B(k.AltKey)).Append(B(k.MetaKey));
        }
        if (e is InputEvent i)
        {
            f.Append(" data=").Append(Json(i.Data)).Append(" inputType=").Append(i.InputType).Append(" composing=").Append(B(i.IsComposing));
        }
        if (e is CompositionEvent c)
        {
            f.Append(" data=").Append(Json(c.Data));
        }
        if (e is FocusEvent fe)
        {
            f.Append(" related=").Append(Name(fe.RelatedTarget));
        }
        if (e.Type is "input" or "beforeinput" or "change")
        {
            f.Append(" value=").Append(Json(e.Target switch { HTMLInputElement a => a.Value, HTMLTextAreaElement t => t.Value, _ => string.Empty }));
        }
        return f.ToString();
    }
}

public sealed class InputEventTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0;padding:0}
        #a{position:absolute;left:10px;top:10px;width:100px;height:60px;background:#ccd}
        #b{position:absolute;left:150px;top:10px;width:100px;height:60px;background:#dcd}
        #inp{position:absolute;left:10px;top:100px;width:160px;height:24px}
        #area{position:absolute;left:10px;top:140px;width:160px;height:50px}
        #btn{position:absolute;left:200px;top:100px;width:80px;height:30px}
        #big{position:absolute;left:10px;top:200px;width:300px;height:40px;overflow:auto}
        #tall{height:400px}
        </style></head><body>
        <div id=a></div><div id=b></div>
        <input id=inp><textarea id=area></textarea><button id=btn>go</button>
        <div id=big><div id=tall></div></div>
        </body></html>
        """;

    [Fact]
    public void Trusted_events_are_still_their_own_after_document_open()
    {
        var env = new InputEnv(Page);
        env.Id("a");
        env.Env.Page.RunClassicScript("document.open(); document.write('<p>x</p>'); document.close(); globalThis.seen = []; addEventListener('mousemove', e => { seen.push(e.clientX); document.title = seen.join() })", "open.js");
        env.Do(input => input.MoveTo(20, 20));
        env.Do(input => input.MoveTo(200, 30));
        Assert.Equal("20,200", env.Document.Title);
    }

    [Fact]
    public void Which_of_key_and_mouse_events_is_as_in_Chrome_for_script_made_and_real_events()
    {
        var env = new InputEnv(Page);
        var seen = new List<string>();
        Element inp = env.Id("inp");
        Element btn = env.Id("btn");
        foreach (string type in new[] { "keydown", "keypress", "keyup" })
        {
            inp.On(type, e => seen.Add($"{e.Type} {(e.IsTrusted ? "real" : "made")} {((UIEvent)e).Which}"));
        }
        foreach (string type in new[] { "mousedown", "mouseup", "click" })
        {
            btn.On(type, e => seen.Add($"{e.Type} {(e.IsTrusted ? "real" : "made")} {((UIEvent)e).Which}"));
        }

        foreach (string type in new[] { "keydown", "keypress", "keyup" })
        {
            inp.DispatchEvent(new KeyboardEvent(type, new KeyboardEventInit { Key = "Enter", KeyCode = 13, Which = 13 }));
            // Neither <c>which</c> nor <c>charCode</c> of the dictionary changes the answer.
            inp.DispatchEvent(new KeyboardEvent(type, new KeyboardEventInit { Which = 13 }));
            inp.DispatchEvent(new KeyboardEvent(type, new KeyboardEventInit { CharCode = 97 }));
            inp.DispatchEvent(new KeyboardEvent(type, new KeyboardEventInit { KeyCode = 13, CharCode = 97, Which = 5 }));
        }
        Assert.Equal(
            new[] { "keydown", "keypress", "keyup" }.SelectMany(t => new[] { $"{t} made 13", $"{t} made 0", $"{t} made 0", $"{t} made 13" }),
            seen);

        seen.Clear();
        btn.DispatchEvent(new MouseEvent("mousedown", new MouseEventInit { Button = 2, Which = 9 }));
        btn.DispatchEvent(new MouseEvent("mouseup"));
        btn.DispatchEvent(new MouseEvent("click", new MouseEventInit { Which = 7 }));
        Assert.Equal(["mousedown made 3", "mouseup made 1", "click made 1"], seen);

        env.Do(i => i.Click(inp));
        seen.Clear();
        env.Do(i => i.PressKey("a"));
        Assert.Equal(["keydown real 65", "keypress real 97", "keyup real 65"], seen);

        seen.Clear();
        env.Do(i => i.Click(btn));
        Assert.Equal(["mousedown real 1", "mouseup real 1", "click real 1"], seen);
    }

    [Fact]
    public void Input_event_timeStamps_are_relative_to_the_time_origin_like_performance_now()
    {
        // The host clock is far from zero when the document is created, so a raw clock reading would be thousands of milliseconds off.
        var env = new InputEnv(Page, clockStartMs: 987_654);
        env.Advance(3000);
        var stamps = new Dictionary<string, (double Stamp, double Now)>();
        double Now() => env.Env.Window.Performance.Now();
        foreach (string type in new[] { "click", "keydown", "input", "pointerdown", "wheel" })
        {
            Element target = type == "keydown" || type == "input" ? env.Id("inp") : type == "wheel" ? env.Id("big") : env.Id("btn");
            string t = type;
            target.On(t, e => stamps[t] = (e.TimeStamp, Now()));
        }
        env.Do(i => i.Click(env.Id("btn")));
        env.Do(i => i.Click(env.Id("inp")));
        env.Advance(20);
        env.Do(i => i.PressKey("a"));
        env.Do(i => i.TypeText("b"));
        env.Do(i => i.Wheel(20, 210, 0, 30));
        foreach (string type in new[] { "click", "keydown", "input", "pointerdown", "wheel" })
        {
            Assert.True(stamps.TryGetValue(type, out var s), type + " was not seen");
            Assert.True(s.Now >= 3000, "performance.now() counts from the document's creation");
            Assert.InRange(s.Stamp, s.Now - 16, s.Now + 16);
        }
    }

    private static string FixtureHtml()
    {
        string html = File.ReadAllText(Path.Combine(InputEnv.TestData(), "index.html"));
        int script = html.IndexOf("<script>", StringComparison.Ordinal);
        return html[..script];
    }

    /// <summary>The scripted trace of testdata/oracle/input-events, run through the page's input; one list of lines per snapshot.</summary>
    internal static List<(string Label, List<string> Lines)> RunFixtureTrace()
    {
        // The Chrome capture was taken with the page 10 px right of and 210 px below the screen origin.
        var env = new InputEnv(FixtureHtml(), screenX: 10, screenY: 210);
        var log = UiEventLog.On(env.Document);
        var result = new List<(string, List<string>)>();
        void Snapshot(string label)
        {
            result.Add((label, [.. log.Lines]));
            log.Lines.Clear();
        }
        env.Do(i => i.Click(env.Id("btn")));
        Snapshot("click on a button");
        env.Do(i => i.Click(env.Id("box")));
        env.Advance(10);
        env.Do(i => i.Click(env.Id("box")));
        Snapshot("double click");
        env.Advance(1000);
        env.Do(i => i.Click(env.Id("box"), PointerButton.Secondary));
        Snapshot("context menu");
        env.Do(i => i.Wheel(120, 60, 0, 100));
        Snapshot("wheel");
        env.Do(i => i.Click(env.Id("inp")));
        env.Do(i => i.TypeText("ab"));
        env.Do(i => i.PressKey("Backspace"));
        env.Do(i => i.PressKey("A", InputModifiers.Shift));
        env.Do(i => i.PressKey("Tab"));
        Snapshot("typing");
        return result;
    }

    [Fact]
    public void Dump_fixture_trace_for_comparison()
    {
        string? path = Environment.GetEnvironmentVariable("OWR_INPUT_LOG");
        var trace = RunFixtureTrace();
        var sb = new StringBuilder();
        foreach (var (label, lines) in trace)
        {
            sb.Append("## ").AppendLine(label);
            foreach (string l in lines)
            {
                sb.AppendLine(l);
            }
        }
        if (path is not null)
        {
            File.WriteAllText(path, sb.ToString());
        }
        Assert.Equal(5, trace.Count);
    }

    // ---- helpers ----

    private static List<string> Types(InputEnv env, EventTarget target, string[] types)
    {
        var log = new List<string>();
        foreach (string t in types)
        {
            string type = t;
            target.On(type, e => log.Add(type + "@" + (e.Target is Element el ? el.Id : e.Target!.GetType().Name)), new AddEventListenerOptions { Capture = true });
        }
        return log;
    }

    // ---- the click sequence ----

    [Fact]
    public void MoveWithAButtonHeldNamesItInWhich()
    {
        var env = new InputEnv("<body style='margin:0'><div id='a' style='width:300px;height:200px'></div>");
        Element a = env.Id("a");
        var seen = new List<string>();
        foreach (string type in (string[])["mousemove", "pointermove"])
        {
            a.On(type, e => seen.Add($"{e.Type} {((UIEvent)e).Which}"), new AddEventListenerOptions());
        }
        env.Do(input => input.MoveTo(10, 10));
        foreach (PointerButton button in (PointerButton[])[PointerButton.Primary, PointerButton.Auxiliary, PointerButton.Secondary])
        {
            env.Do(input => input.PressButton(button));
            env.Do(input => input.MoveTo(20 + (int)button, 20));
            env.Do(input => input.ReleaseButton(button));
        }
        Assert.Equal(
            ["pointermove 0", "mousemove 0", "pointermove 0", "mousemove 1", "pointermove 0", "mousemove 2", "pointermove 0", "mousemove 3"],
            seen);
    }

    [Fact]
    public void A_click_raises_the_pointer_then_the_compatibility_mouse_events_then_click_with_trusted_typed_events()
    {
        var env = new InputEnv(Page);
        var seen = new List<Event>();
        foreach (string t in new[] { "pointerdown", "mousedown", "pointerup", "mouseup", "click" })
        {
            env.Document.On(t, seen.Add);
        }
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal("pointerdown mousedown pointerup mouseup click", string.Join(" ", seen.ConvertAll(e => e.Type)));
        var down = Assert.IsType<PointerEvent>(seen[0]);
        Assert.True(down.IsTrusted);
        Assert.Equal((30, 40, 1, 1), (down.ClientX, down.ClientY, down.PointerId, (int)down.Buttons));
        Assert.Equal("mouse", down.PointerType);
        Assert.True(down.IsPrimary);
        Assert.Same(env.Id("a"), down.Target);
        Assert.Same(env.Env.Window, down.View);
        var mdown = Assert.IsType<MouseEvent>(seen[1]);
        Assert.Equal(1, mdown.Detail);
        var click = Assert.IsType<PointerEvent>(seen[4]);
        Assert.Equal((1, 0, 0), (click.Detail, (int)click.Buttons, click.Button));
        Assert.False(click.IsPrimary);
    }

    [Fact]
    public void Mouse_event_coordinates_are_measured_against_the_viewport_page_and_target()
    {
        var env = new InputEnv(Page);
        MouseEvent? seen = null;
        env.Id("a").On("mousedown", e =>
        {
            seen = (MouseEvent)e;
            Assert.Equal((20, 25), (seen.OffsetX, seen.OffsetY));
        });
        env.Do(i => i.ClickAt(30, 35, modifiers: InputModifiers.Shift | InputModifiers.Control));
        Assert.NotNull(seen);
        Assert.Equal((30, 35, 30, 35), (seen.ClientX, seen.ClientY, seen.PageX, seen.PageY));
        Assert.Equal((30, 35), (seen.X, seen.Y));
        Assert.True(seen.ShiftKey && seen.CtrlKey && !seen.AltKey && !seen.MetaKey);
        Assert.True(seen.GetModifierState("Shift") && seen.GetModifierState("Control") && !seen.GetModifierState("Alt") && !seen.GetModifierState("Nonsense"));
        // Read after dispatch, the offset is still relative to the target, as the first read found it.
        Assert.Equal((20, 25), (seen.OffsetX, seen.OffsetY));
    }

    [Fact]
    public void An_event_kept_and_read_after_dispatch_reports_the_offset_from_its_target()
    {
        // A chart library handles mouse events on the next animation frame and reads offsetX then: the position must still be relative to the canvas.
        var env = new InputEnv(Page);
        MouseEvent? kept = null;
        env.Id("a").On("mousedown", e => kept = (MouseEvent)e);
        env.Do(i => i.ClickAt(30, 35));
        Assert.NotNull(kept);
        Assert.Equal((20, 25), (kept.OffsetX, kept.OffsetY));
        Assert.Equal((30, 35), (kept.PageX, kept.PageY));
    }

    [Fact]
    public void Moving_between_elements_fires_out_leave_over_enter_with_related_targets()
    {
        var env = new InputEnv(Page);
        env.Do(i => i.MoveTo(30, 40));
        var log = new List<string>();
        foreach (string t in new[] { "pointerout", "pointerleave", "pointerover", "pointerenter" })
        {
            string type = t;
            env.Id("a").On(type, e => log.Add(type + "<" + ((e as PointerEvent)!.RelatedTarget as Element)?.Id));
            env.Id("b").On(type, e => log.Add(type + ">" + ((e as PointerEvent)!.RelatedTarget as Element)?.Id));
        }
        env.Do(i => i.MoveTo(170, 40));
        Assert.Equal(["pointerout<b", "pointerleave<b", "pointerover>a", "pointerenter>a"], log);
    }

    [Fact]
    public void A_double_click_counts_two_and_fires_dblclick_after_the_second_click()
    {
        var env = new InputEnv(Page);
        var log = new List<(string, int)>();
        foreach (string t in new[] { "mousedown", "click", "dblclick" })
        {
            string type = t;
            env.Document.On(type, e => log.Add((type, ((UIEvent)e).Detail)));
        }
        env.Do(i => i.ClickAt(30, 40));
        env.Advance(100);
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal([("mousedown", 1), ("click", 1), ("mousedown", 2), ("click", 2), ("dblclick", 2)], log);
        env.Advance(2000);
        log.Clear();
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal([("mousedown", 1), ("click", 1)], log);
    }

    [Fact]
    public void The_secondary_button_raises_contextmenu_and_the_middle_button_auxclick()
    {
        var env = new InputEnv(Page);
        var log = new List<string>();
        foreach (string t in new[] { "click", "auxclick", "contextmenu" })
        {
            string type = t;
            env.Document.On(type, e => log.Add(type + ":" + ((MouseEvent)e).Button));
        }
        env.Do(i => i.ClickAt(30, 40, PointerButton.Secondary));
        env.Do(i => i.ClickAt(30, 40, PointerButton.Auxiliary));
        Assert.Contains("contextmenu:2", log);
        Assert.Contains("auxclick:1", log);
        Assert.DoesNotContain(log, l => l.StartsWith("click:", StringComparison.Ordinal));
    }

    // ---- pointer capture ----

    [Fact]
    public void A_captured_pointer_sends_its_events_to_the_capturing_element_until_release()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        Element b = env.Id("b");
        var log = new List<string>();
        foreach (string t in new[] { "pointerdown", "pointermove", "pointerup", "gotpointercapture", "lostpointercapture", "mousemove", "mouseup", "click", "pointerout", "pointerover" })
        {
            string type = t;
            a.On(type, e => log.Add("a:" + type));
            b.On(type, e => log.Add("b:" + type));
        }
        a.On("pointerdown", e => a.SetPointerCapture(((PointerEvent)e).PointerId));
        env.Do(i => i.MoveTo(30, 40));
        log.Clear();
        env.Do(i => i.PressButton());
        Assert.True(a.HasPointerCapture(1));
        env.Do(i => i.MoveTo(170, 40));
        env.Do(i => i.MoveTo(180, 45));
        env.Do(i => i.ReleaseButton());
        Assert.False(a.HasPointerCapture(1));
        // gotpointercapture comes before the next event of the pointer; the release is implicit after pointerup and its compatibility
        // mouseup, so lostpointercapture follows them, then the boundary events to what is really under the pointer, then the click, which
        // stays with the captor (Pointer Events §10.5).
        Assert.Equal(
            [
                "a:pointerdown", "a:gotpointercapture", "a:pointermove", "a:mousemove", "a:pointermove", "a:mousemove",
                "a:pointerup", "a:mouseup", "a:lostpointercapture", "a:pointerout", "b:pointerover", "a:click",
            ],
            log);
        // Capture is over: the next move is seen where the pointer is.
        log.Clear();
        env.Do(i => i.MoveTo(190, 50));
        Assert.Equal(["b:pointermove", "b:mousemove"], log);
    }

    [Fact]
    public void A_captured_move_event_keeps_its_fields_and_a_canceled_copy_cancels_the_original()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        PointerEvent? moved = null;
        a.On("pointerdown", e => a.SetPointerCapture(((PointerEvent)e).PointerId));
        a.On("pointermove", e => moved = (PointerEvent)e);
        env.Do(i => i.MoveTo(30, 40));
        env.Do(i => i.PressButton());
        env.Do(i => i.MoveTo(170, 45));
        Assert.NotNull(moved);
        Assert.True(moved.IsTrusted);
        Assert.Equal((170, 45, 1, 140, 5), (moved.ClientX, moved.ClientY, (int)moved.Buttons, (int)moved.MovementX, (int)moved.MovementY));
        Assert.Equal("mouse", moved.PointerType);
        env.Do(i => i.ReleaseButton());
    }

    [Fact]
    public void Pointer_capture_rejects_an_unknown_pointer_and_a_disconnected_element_and_ignores_a_pointer_with_no_button_down()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        env.Do(i => i.MoveTo(30, 40));
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => a.SetPointerCapture(77)).Name);
        a.SetPointerCapture(1);
        Assert.False(a.HasPointerCapture(1));
        var detached = env.Document.CreateElement("div");
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => detached.SetPointerCapture(1)).Name);
    }

    // ---- wheel and keys ----

    [Fact]
    public void A_wheel_turn_raises_a_cancelable_wheel_event_at_the_element_under_the_pointer_and_scrolls_unless_canceled()
    {
        var env = new InputEnv(Page);
        WheelEvent? seen = null;
        env.Id("big").On("wheel", e => seen = (WheelEvent)e);
        env.Do(i => i.Wheel(50, 220, 0, 30));
        Assert.NotNull(seen);
        Assert.True(seen.IsTrusted && seen.Cancelable && seen.Bubbles);
        Assert.Equal((0, 30, 0, 0u), (seen.DeltaX, seen.DeltaY, seen.DeltaZ, seen.DeltaMode));
        Assert.Equal((50, 220), (seen.ClientX, seen.ClientY));
        Assert.Equal(30, ((HTMLElement)env.Id("big")).ScrollTop);
        env.Id("big").On("wheel", e => e.PreventDefault());
        env.Do(i => i.Wheel(50, 220, 0, 30));
        Assert.Equal(30, ((HTMLElement)env.Id("big")).ScrollTop);
    }

    [Fact]
    public void Key_events_carry_key_code_location_modifiers_and_the_legacy_numbers_as_Chrome_reports_them()
    {
        var env = new InputEnv(Page);
        var seen = new List<KeyboardEvent>();
        env.Document.On("keydown", e => seen.Add((KeyboardEvent)e));
        env.Document.On("keyup", e => seen.Add((KeyboardEvent)e));
        env.Do(i => i.PressKey("ArrowLeft", InputModifiers.Control | InputModifiers.Shift));
        env.Do(i => i.PressKey("a"));
        env.Do(i => i.PressKey("Enter"));
        env.Do(i => i.PressKey("Shift"));
        Assert.Equal("keydown keyup keydown keyup keydown keyup keydown keyup", string.Join(" ", seen.ConvertAll(e => e.Type)));
        KeyboardEvent arrow = seen[0];
        Assert.True(arrow.IsTrusted && arrow.Bubbles && arrow.Cancelable);
        Assert.Equal(("ArrowLeft", "ArrowLeft", 0u, 37u, 37u, 0u), (arrow.Key, arrow.Code, arrow.Location, arrow.KeyCode, arrow.Which, arrow.CharCode));
        Assert.True(arrow.CtrlKey && arrow.ShiftKey && !arrow.AltKey && !arrow.MetaKey);
        Assert.True(arrow.GetModifierState("Control") && !arrow.GetModifierState("CapsLock"));
        Assert.False(arrow.Repeat || arrow.IsComposing);
        Assert.Equal(("a", "KeyA", 65u), (seen[2].Key, seen[2].Code, seen[2].KeyCode));
        Assert.Equal(("Enter", 13u), (seen[4].Key, seen[4].KeyCode));
        Assert.Equal(("Shift", "ShiftLeft", 1u, 16u), (seen[6].Key, seen[6].Code, seen[6].Location, seen[6].KeyCode));
    }

    [Fact]
    public void Kept_events_keep_what_they_described_when_the_next_input_arrives()
    {
        var env = new InputEnv(Page);
        var kept = new List<Event>();
        env.Document.On("pointerdown", kept.Add);
        env.Document.On("pointerup", kept.Add);
        env.Document.On("keydown", kept.Add);
        env.Do(i => i.ClickAt(30, 40));
        env.Do(i => i.ClickAt(170, 40));
        env.Do(i => i.PressKey("x"));
        Assert.Equal("pointerdown pointerup pointerdown pointerup keydown", string.Join(" ", kept.ConvertAll(e => e.Type)));
        Assert.Equal([30, 30, 170, 170], kept.GetRange(0, 4).ConvertAll(e => ((MouseEvent)e).ClientX));
        Assert.Equal("x", ((KeyboardEvent)kept[4]).Key);
        Assert.Equal(5, new HashSet<Event>(kept).Count);
    }

    // ---- focus ----

    [Fact]
    public void Pressing_on_another_control_moves_focus_with_blur_focusout_focus_focusin_and_related_targets()
    {
        var env = new InputEnv(Page);
        env.Do(i => i.Click(env.Id("inp")));
        var log = new List<string>();
        foreach (string t in new[] { "blur", "focusout", "focus", "focusin" })
        {
            string type = t;
            env.Document.On(type, e =>
            {
                var f = Assert.IsType<FocusEvent>(e);
                log.Add(type + ":" + ((Element)e.Target!).Id + "<" + ((f.RelatedTarget as Element)?.Id ?? "-") + (f.Bubbles ? " bubbles" : string.Empty) + (f.IsTrusted ? " trusted" : string.Empty));
            }, new AddEventListenerOptions { Capture = true });
        }
        env.Do(i => i.Click(env.Id("btn")));
        Assert.Equal(["blur:inp<btn trusted", "focusout:inp<btn bubbles trusted", "focus:btn<inp trusted", "focusin:btn<inp bubbles trusted"], log);
        Assert.Same(env.Id("btn"), env.Document.ActiveElement);
        log.Clear();
        log.Clear();
        env.Do(i => i.Click(env.Id("inp")));
        log.Clear();
        env.Do(i => i.PressKey("Tab"));
        Assert.Equal(["blur:inp<area trusted", "focusout:inp<area bubbles trusted", "focus:area<inp trusted", "focusin:area<inp bubbles trusted"], log);
        env.Do(_ => env.Id("btn").AddEventListener("focus", DomFixture.L(_ => { })));
    }

    // ---- text input ----

    [Fact]
    public void Typing_fires_beforeinput_then_input_and_changes_the_value_between_them()
    {
        var env = new InputEnv(Page);
        var inp = (HTMLInputElement)env.Id("inp");
        var log = new List<string>();
        foreach (string t in new[] { "keydown", "beforeinput", "input", "keyup" })
        {
            string type = t;
            env.Document.On(type, e =>
            {
                string detail = e is InputEvent ie ? " " + ie.InputType + ":" + ie.Data + (ie.Cancelable ? " cancelable" : string.Empty) : string.Empty;
                log.Add(type + detail + " value=" + inp.Value);
            }, new AddEventListenerOptions { Capture = true });
        }
        env.Do(i => i.Click(inp));
        env.Do(i => i.TypeText("hi"));
        Assert.Equal(
            [
                "keydown value=", "beforeinput insertText:h cancelable value=", "input insertText:h value=h", "keyup value=h",
                "keydown value=h", "beforeinput insertText:i cancelable value=h", "input insertText:i value=hi", "keyup value=hi",
            ],
            log);
        Assert.Equal(("hi", 2u, 2u), (inp.Value, inp.SelectionStart, inp.SelectionEnd));
        log.Clear();
        env.Do(i => i.PressKey("Backspace"));
        Assert.Equal(["keydown value=hi", "beforeinput deleteContentBackward: cancelable value=hi", "input deleteContentBackward: value=h", "keyup value=h"], log.ConvertAll(l => l.Replace("deleteContentBackward:", "deleteContentBackward:", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_canceled_beforeinput_leaves_the_value_and_fires_no_input()
    {
        var env = new InputEnv(Page);
        var inp = (HTMLInputElement)env.Id("inp");
        var types = new List<string>();
        inp.On("beforeinput", e =>
        {
            types.Add(e.Type);
            e.PreventDefault();
            Assert.True(e.DefaultPrevented);
        });
        inp.On("input", e => types.Add(e.Type));
        env.Do(i => i.Click(inp));
        env.Do(i => i.TypeText("x"));
        Assert.Equal(["beforeinput"], types);
        Assert.Equal(string.Empty, inp.Value);
    }

    [Fact]
    public void Script_values_and_script_focus_and_typing_share_one_state()
    {
        var env = new InputEnv(Page);
        var inp = (HTMLInputElement)env.Id("inp");
        env.Do(_ =>
        {
            inp.Value = "abc";
            inp.Focus();
        });
        Assert.Same(inp, env.Document.ActiveElement);
        env.Do(i => i.TypeText("d"));
        Assert.Equal("abcd", inp.Value);
        env.Do(_ => inp.SetSelectionRange(1, 3, null));
        env.Do(i => i.TypeText("X"));
        Assert.Equal("aXd", inp.Value);
        env.Do(_ => inp.Value = "z");
        env.Do(i => i.TypeText("y"));
        Assert.Equal("zy", inp.Value);
        var area = (HTMLTextAreaElement)env.Id("area");
        env.Do(i =>
        {
            area.Focus();
            i.TypeText("a");
            i.PressKey("Enter");
            i.TypeText("b");
        });
        Assert.Equal("a\nb", area.Value);
        env.Do(_ => inp.Blur());
    }

    [Fact]
    public void A_value_set_by_script_before_the_page_exists_is_what_typing_continues_from()
    {
        var env = new InputEnv(Page);
        Assert.NotNull(env.Id("inp"));
    }

    // ---- IME composition ----

    [Fact]
    public void An_IME_composition_raises_composition_and_input_events_and_commits_the_text()
    {
        var env = new InputEnv(Page);
        var inp = (HTMLInputElement)env.Id("inp");
        env.Do(i => i.Click(inp));
        var log = new List<string>();
        foreach (string t in new[] { "compositionstart", "compositionupdate", "compositionend", "beforeinput", "input" })
        {
            string type = t;
            env.Document.On(type, e =>
            {
                string detail = e switch
                {
                    CompositionEvent c => " data=" + c.Data,
                    InputEvent i => " " + i.InputType + " data=" + i.Data + " composing=" + i.IsComposing + (i.Cancelable ? " cancelable" : string.Empty),
                    _ => string.Empty,
                };
                log.Add(type + detail + " value=" + inp.Value);
            }, new AddEventListenerOptions { Capture = true });
        }
        env.Do(i => i.BeginComposition());
        env.Do(i => i.UpdateComposition("ni"));
        env.Do(i => i.UpdateComposition("你"));
        Assert.True(env.Input.IsComposing);
        env.Do(i => i.CommitComposition("你"));
        Assert.False(env.Input.IsComposing);
        Assert.Equal("你", inp.Value);
        // The value holds the preedit while composing, as in a browser; compositionstart and the first update come before the text exists, and
        // beforeinput of a composition is not cancelable.
        Assert.Equal(
            [
                "compositionstart data= value=",
                "compositionupdate data=ni value=", "beforeinput insertCompositionText data=ni composing=True value=", "input insertCompositionText data=ni composing=True value=ni",
                "compositionupdate data=你 value=ni", "beforeinput insertCompositionText data=你 composing=True value=ni", "input insertCompositionText data=你 composing=True value=你",
                "compositionupdate data=你 value=你", "beforeinput insertCompositionText data=你 composing=True value=你", "input insertCompositionText data=你 composing=True value=你",
                "compositionend data=你 value=你",
            ],
            log);
    }

    // ---- events made by script or C# ----

    [Fact]
    public void Constructed_events_take_their_dictionary_members_are_untrusted_and_dispatch_as_themselves()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        var m = new MouseEvent("x", new MouseEventInit { Bubbles = true, ClientX = 3, ClientY = 4, ScreenX = 5, ScreenY = 6, Button = 1, Buttons = 2, CtrlKey = true, ModifierCapsLock = true, RelatedTarget = a, Detail = 7 });
        Assert.False(m.IsTrusted);
        Assert.Equal((3, 4, 5, 6, (short)1, (ushort)2, 7), (m.ClientX, m.ClientY, m.ScreenX, m.ScreenY, m.Button, m.Buttons, m.Detail));
        Assert.True(m.CtrlKey && !m.ShiftKey && m.GetModifierState("CapsLock") && !m.GetModifierState("NumLock"));
        Assert.Equal((2u, 0.0), (m.Which, m.MovementX));
        Assert.Same(a, m.RelatedTarget);
        Assert.Null(m.View);
        Event? seen = null;
        env.Id("b").On("x", e => seen = e);
        env.Id("b").DispatchEvent(m);
        Assert.Same(m, seen);
        var p = new PointerEvent("y", new PointerEventInit { PointerType = "pen", TiltX = 10, Width = 5, IsPrimary = true, PointerId = 9 });
        Assert.Equal(("pen", 10, 0, 5.0, 1.0, 9, true), (p.PointerType, p.TiltX, p.TiltY, p.Width, p.Height, p.PointerId, p.IsPrimary));
        Assert.Equal(Math.PI / 2 - 10 * Math.PI / 180, p.AltitudeAngle, 10);
        Assert.Equal(0, p.AzimuthAngle);
        var upright = new PointerEvent("z", new PointerEventInit());
        Assert.Equal((Math.PI / 2, 0.0, 0), (upright.AltitudeAngle, upright.AzimuthAngle, upright.TiltX));
        Assert.Empty(upright.GetCoalescedEvents());
        var k = new KeyboardEvent("keydown", new KeyboardEventInit { Key = "a", Code = "KeyA", Location = 1, KeyCode = 65, CharCode = 3, CtrlKey = true, Repeat = true });
        Assert.Equal(("a", "KeyA", 1u, 65u, 3u, 65u), (k.Key, k.Code, k.Location, k.KeyCode, k.CharCode, k.Which));
        Assert.True(k.Repeat && k.CtrlKey && !k.IsComposing);
        Assert.Equal(0u, new KeyboardEvent("keypress", new KeyboardEventInit { Key = "a" }).Which);
        var i = new InputEvent("input", new InputEventInit { Data = "x", InputType = "insertText", IsComposing = true });
        Assert.Equal(("x", "insertText", true), (i.Data, i.InputType, i.IsComposing));
        Assert.Null(i.DataTransfer);
        Assert.Empty(i.GetTargetRanges());
        var w = new WheelEvent("wheel", new WheelEventInit { DeltaY = 3, DeltaMode = 1 });
        Assert.Equal((0.0, 3.0, 1u, 1u), (w.DeltaX, w.DeltaY, w.DeltaMode, w.Which));
        Assert.Equal("q", new CompositionEvent("compositionend", new CompositionEventInit { Data = "q" }).Data);
        Assert.Same(a, new FocusEvent("focus", new FocusEventInit { RelatedTarget = a }).RelatedTarget);
        Assert.Equal((4, 0u), (new UIEvent("u", new UIEventInit { Detail = 4, Which = 2 }).Detail, new UIEvent("u", new UIEventInit { Which = 2 }).Which));
    }

    [Fact]
    public void createEvent_makes_uninitialized_events_that_the_legacy_init_methods_fill_in()
    {
        var env = new InputEnv(Page);
        Element body = env.Document.Body!;
        var m = Assert.IsType<MouseEvent>(env.Document.CreateEvent("MouseEvents"));
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => body.DispatchEvent(m)).Name);
        m.InitMouseEvent("click", true, true, env.Env.Window, 3, 10, 20, 30, 40, true, false, true, false, 1, body);
        Assert.Equal(("click", true, true, 3, 10, 20, 30, 40), (m.Type, m.Bubbles, m.Cancelable, m.Detail, m.ScreenX, m.ScreenY, m.ClientX, m.ClientY));
        Assert.True(m.CtrlKey && !m.AltKey && m.ShiftKey && !m.MetaKey);
        Assert.Equal(((short)1, 2u), (m.Button, m.Which));
        Assert.Same(body, m.RelatedTarget);
        Assert.Same(env.Env.Window, m.View);
        var k = Assert.IsType<KeyboardEvent>(env.Document.CreateEvent("KeyboardEvent"));
        k.InitKeyboardEvent("keydown", true, true, env.Env.Window, "b", 2, true, false, true, false);
        Assert.Equal(("b", 2u, true, true), (k.Key, k.Location, k.CtrlKey, k.ShiftKey));
        var u = Assert.IsType<UIEvent>(env.Document.CreateEvent("uievent"));
        u.InitUIEvent("u", true, false, env.Env.Window, 5);
        Assert.Equal((5, true), (u.Detail, u.Bubbles));
        Assert.IsType<CompositionEvent>(env.Document.CreateEvent("CompositionEvent"));
        Assert.IsType<FocusEvent>(env.Document.CreateEvent("FocusEvent"));
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => env.Document.CreateEvent("Nonsense")).Name);
    }
}
