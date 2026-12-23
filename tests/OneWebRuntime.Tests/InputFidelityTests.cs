using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Events;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Pointer capture, click counts, key presses, the context menu, screen coordinates, pen and touch input over the renderer's input model.</summary>
public sealed class InputFidelityTests
{
    private const string Page = """
        <!doctype html><html><head><style>
        html,body{margin:0;padding:0}
        #a{position:absolute;left:10px;top:10px;width:100px;height:60px;background:#ccd}
        #b{position:absolute;left:150px;top:10px;width:100px;height:60px;background:#dcd}
        #inp{position:absolute;left:10px;top:100px;width:160px;height:24px}
        </style></head><body><div id=a></div><div id=b></div><input id=inp></body></html>
        """;

    private static List<string> Log(InputEnv env, string[] types, params string[] ids)
    {
        var log = new List<string>();
        foreach (string id in ids)
        {
            Element el = env.Id(id);
            foreach (string t in types)
            {
                string type = t;
                string name = id;
                el.On(type, e => log.Add(name + ":" + type));
            }
        }
        return log;
    }

    // ---- pointer capture ----

    [Fact]
    public void Releasing_a_capture_fires_lostpointercapture_before_the_pointers_next_event_and_events_return_to_the_element_under_it()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        var log = Log(env, ["gotpointercapture", "lostpointercapture", "pointermove", "pointerup"], "a", "b");
        a.On("pointerdown", e => a.SetPointerCapture(((PointerEvent)e).PointerId));
        env.Do(i => i.MoveTo(30, 40));
        env.Do(i => i.PressButton());
        Assert.True(a.HasPointerCapture(1));
        env.Do(i => i.MoveTo(170, 40));
        a.ReleasePointerCapture(1);
        Assert.False(a.HasPointerCapture(1));
        log.Clear();
        env.Do(i => i.MoveTo(180, 40));
        // The release is pending until the pointer's next event; that event then goes to what is under the pointer.
        Assert.Equal(["a:lostpointercapture", "b:pointermove"], log);
        env.Do(i => i.ReleaseButton());
    }

    [Fact]
    public void Capture_is_released_implicitly_after_pointerup_and_lostpointercapture_names_the_pointer()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        var lost = new List<(int Id, string Type)>();
        a.On("pointerdown", e => a.SetPointerCapture(((PointerEvent)e).PointerId));
        a.On("lostpointercapture", e => lost.Add((((PointerEvent)e).PointerId, e.Type)));
        a.On("gotpointercapture", e => lost.Add((((PointerEvent)e).PointerId, e.Type)));
        env.Do(i => i.MoveTo(30, 40));
        env.Do(i => i.PressButton());
        env.Do(i => i.MoveTo(200, 40));
        env.Do(i => i.ReleaseButton());
        Assert.Equal([(1, "gotpointercapture"), (1, "lostpointercapture")], lost);
        Assert.False(a.HasPointerCapture(1));
    }

    [Fact]
    public void Capture_errors_follow_Pointer_Events()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        env.Do(i => i.MoveTo(30, 40));
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => a.SetPointerCapture(42)).Name);
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => a.ReleasePointerCapture(42)).Name);
        Element detached = env.Document.CreateElement("div");
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => detached.SetPointerCapture(1)).Name);
        // No button is down, so the mouse takes no capture and that is not an error.
        a.SetPointerCapture(1);
        Assert.False(a.HasPointerCapture(1));
        // Releasing a capture another element holds does nothing.
        env.Do(i => i.PressButton());
        env.Id("b").SetPointerCapture(1);
        a.ReleasePointerCapture(1);
        Assert.True(env.Id("b").HasPointerCapture(1));
        env.Do(i => i.ReleaseButton());
    }

    [Fact]
    public void A_touch_press_is_captured_by_the_element_it_lands_on()
    {
        var env = new InputEnv(Page);
        var log = Log(env, ["gotpointercapture", "lostpointercapture", "pointerdown", "pointermove", "pointerup"], "a", "b");
        var finger = new PointerDevice("touch", 2);
        env.Do(i => i.MoveTo(finger, 30, 40));
        env.Do(i => i.Press(finger));
        Assert.True(env.Id("a").HasPointerCapture(2));
        env.Do(i => i.MoveTo(finger, 200, 40));
        env.Do(i => i.Release(finger));
        Assert.Equal(["a:pointerdown", "a:gotpointercapture", "a:pointermove", "a:pointerup", "a:lostpointercapture"], log);
    }

    // ---- click counts, keys, context menu, screen position ----

    [Fact]
    public void A_double_click_reports_detail_1_then_2_and_a_pause_starts_the_count_again()
    {
        var env = new InputEnv(Page);
        var seen = new List<(string, int)>();
        foreach (string t in new[] { "mousedown", "mouseup", "click", "dblclick" })
        {
            string type = t;
            env.Document.On(type, e => seen.Add((type, ((UIEvent)e).Detail)));
        }
        env.Do(i => i.ClickAt(30, 40));
        env.Advance(80);
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal([("mousedown", 1), ("mouseup", 1), ("click", 1), ("mousedown", 2), ("mouseup", 2), ("click", 2), ("dblclick", 2)], seen);
        seen.Clear();
        env.Advance(3000);
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal([("mousedown", 1), ("mouseup", 1), ("click", 1)], seen);
    }

    [Fact]
    public void A_character_key_fires_keypress_between_keydown_and_beforeinput_with_the_legacy_codes()
    {
        var env = new InputEnv(Page);
        var seen = new List<string>();
        var press = new List<KeyboardEvent>();
        foreach (string t in new[] { "keydown", "keypress", "beforeinput", "input", "keyup" })
        {
            string type = t;
            env.Document.On(type, e =>
            {
                seen.Add(type);
                if (type == "keypress")
                {
                    press.Add((KeyboardEvent)e);
                }
            });
        }
        env.Do(i => i.Click(env.Id("inp")));
        seen.Clear();
        env.Do(i => i.PressKey("a"));
        Assert.Equal(["keydown", "keypress", "beforeinput", "input", "keyup"], seen);
        KeyboardEvent kp = Assert.Single(press);
        Assert.Equal(("a", 97u, 97u, 97u), (kp.Key, kp.KeyCode, kp.CharCode, kp.Which));
        Assert.True(kp.IsTrusted && kp.Bubbles && kp.Cancelable);
        // Control chords and non-character keys make no keypress.
        seen.Clear();
        press.Clear();
        env.Do(i => i.PressKey("a", InputModifiers.Control));
        env.Do(i => i.PressKey("ArrowLeft"));
        Assert.Empty(press);
    }

    [Fact]
    public void Canceling_keypress_stops_the_typing()
    {
        var env = new InputEnv(Page);
        env.Document.On("keypress", e => e.PreventDefault());
        env.Do(i => i.Click(env.Id("inp")));
        env.Do(i => i.PressKey("x"));
        Assert.Equal(string.Empty, ((Html.HTMLInputElement)env.Id("inp")).Value);
    }

    [Fact]
    public void The_secondary_button_fires_contextmenu_at_the_press_and_auxclick_at_the_release()
    {
        var env = new InputEnv(Page);
        var log = new List<string>();
        foreach (string t in new[] { "pointerdown", "mousedown", "contextmenu", "pointerup", "mouseup", "auxclick", "click" })
        {
            string type = t;
            env.Document.On(type, e => log.Add(type + ":" + ((MouseEvent)e).Buttons));
        }
        env.Do(i => i.ClickAt(30, 40, PointerButton.Secondary));
        Assert.Equal(["pointerdown:2", "mousedown:2", "contextmenu:2", "pointerup:0", "mouseup:0", "auxclick:0"], log);
    }

    [Fact]
    public void Screen_coordinates_add_the_windows_place_on_the_screen_and_window_screenX_reports_it()
    {
        var env = new InputEnv(Page, screenX: 100, screenY: 200);
        MouseEvent? down = null;
        PointerEvent? ptr = null;
        env.Document.On("mousedown", e => down = (MouseEvent)e);
        env.Document.On("pointerdown", e => ptr = (PointerEvent)e);
        env.Do(i => i.ClickAt(30, 40));
        Assert.Equal((30, 40, 130, 240), (down!.ClientX, down.ClientY, down.ScreenX, down.ScreenY));
        Assert.Equal((130, 240), (ptr!.ScreenX, ptr.ScreenY));
        Assert.Equal((100, 200), (env.Env.Window.ScreenX, env.Env.Window.ScreenY));
        env.Env.Factory.Current!.ScreenOffsetX = 5;
        Assert.Equal(5, env.Env.Window.ScreenLeft);
    }

    // ---- pen ----

    [Fact]
    public void A_pen_hovers_and_its_pointer_events_carry_the_contact_geometry()
    {
        var env = new InputEnv(Page);
        var seen = new List<PointerEvent>();
        foreach (string t in new[] { "pointerover", "pointermove", "pointerdown", "pointerup" })
        {
            env.Document.On(t, e => seen.Add((PointerEvent)e));
        }
        var mouseEvents = new List<string>();
        env.Document.On("mousedown", e => mouseEvents.Add(e.Type));
        var pen = new PointerDevice("pen", 3) { Width = 4, Height = 6, TiltX = 20, TiltY = -30, Twist = 90, TangentialPressure = 0.25, Pressure = 0.75 };
        env.Do(i => i.MoveTo(pen, 30, 40));
        Assert.Contains(seen, e => e.Type == "pointerover" && e.PointerType == "pen");
        env.Do(i => i.Press(pen));
        env.Do(i => i.Release(pen));
        PointerEvent down = seen.First(e => e.Type == "pointerdown");
        Assert.Equal(("pen", 3, true), (down.PointerType, down.PointerId, down.IsPrimary));
        Assert.Equal((4d, 6d, 20, -30, 90, 0.25f, 0.75f), (down.Width, down.Height, down.TiltX, down.TiltY, down.Twist, down.TangentialPressure, down.Pressure));
        Assert.Equal(["mousedown"], mouseEvents);
    }

    // ---- touch ----

    [Fact]
    public void A_touch_sequence_fires_pointer_events_and_touch_events_with_the_three_lists()
    {
        var env = new InputEnv(Page);
        var log = new List<string>();
        var touches = new List<TouchEvent>();
        foreach (string t in new[] { "pointerdown", "touchstart", "mousedown", "pointermove", "touchmove", "pointerup", "touchend", "mouseup", "click" })
        {
            string type = t;
            env.Document.On(type, e =>
            {
                log.Add(type);
                if (e is TouchEvent te)
                {
                    touches.Add(te);
                }
            });
        }
        var finger = new PointerDevice("touch", 2) { Width = 20, Height = 30, Twist = 100 };
        env.Do(i => i.MoveTo(finger, 30, 40));
        env.Do(i => i.Press(finger));
        // Within the touch slop: a contact that moves further is no tap and makes no click.
        env.Do(i => i.MoveTo(finger, 36, 46));
        env.Do(i => i.Release(finger));
        // A touch event follows its pointer event; the compatibility mouse events of a tap come after touchend, as in Chrome (Touch Events \u00a77, Pointer Events \u00a711.3).
        Assert.Equal(["pointerdown", "touchstart", "pointermove", "touchmove", "pointerup", "touchend", "mousedown", "mouseup", "click"], log);
        TouchEvent start = touches[0];
        Assert.True(start.IsTrusted && start.Bubbles && start.Cancelable && start.Composed);
        Assert.Equal(1u, start.Touches.Length);
        Touch t0 = start.ChangedTouches[0]!;
        Assert.Equal((0, 30d, 40d, 10f, 15f), (t0.Identifier, t0.ClientX, t0.ClientY, t0.RadiusX, t0.RadiusY));
        // The contact ellipse turns by the twist modulo 90 (Touch Events section 5).
        Assert.Equal(10f, t0.RotationAngle);
        Assert.Same(env.Id("a"), t0.Target);
        Assert.Equal(1u, start.TargetTouches.Length);
        TouchEvent move = touches[1];
        Assert.Equal((36d, 46d), (move.ChangedTouches[0]!.ClientX, move.ChangedTouches[0]!.ClientY));
        // The touch stays targeted at the element it started on and its end lists nothing as still down.
        TouchEvent end = touches[2];
        Assert.Equal((0u, 0u, 1u), (end.Touches.Length, end.TargetTouches.Length, end.ChangedTouches.Length));
        Assert.Same(env.Id("a"), end.ChangedTouches[0]!.Target);
        Assert.Same(end.ChangedTouches[0], end.ChangedTouches.Item(0));
        Assert.Null(end.ChangedTouches.Item(1));
    }

    [Fact]
    public void A_second_finger_adds_to_touches_and_to_targetTouches_only_on_the_same_element()
    {
        var env = new InputEnv(Page);
        var touches = new List<TouchEvent>();
        env.Document.On("touchstart", e => touches.Add((TouchEvent)e));
        var f1 = new PointerDevice("touch", 2);
        var f2 = new PointerDevice("touch", 3) { IsPrimary = false };
        var f3 = new PointerDevice("touch", 4) { IsPrimary = false };
        env.Do(i => i.MoveTo(f1, 30, 40));
        env.Do(i => i.Press(f1));
        env.Do(i => i.MoveTo(f2, 180, 40));
        env.Do(i => i.Press(f2));
        env.Do(i => i.MoveTo(f3, 50, 40));
        env.Do(i => i.Press(f3));
        Assert.Equal(3, touches.Count);
        Assert.Equal((2u, 1u, 1u), (touches[1].Touches.Length, touches[1].TargetTouches.Length, touches[1].ChangedTouches.Length));
        Assert.Equal((3u, 2u, 1u), (touches[2].Touches.Length, touches[2].TargetTouches.Length, touches[2].ChangedTouches.Length));
        // Touches are numbered from 0 within a sequence, not by pointer id, as in Chrome.
        Assert.Equal([0, 1, 2], touches[2].Touches.Items().Select(t => t.Identifier).ToArray());
        env.Do(i => i.Cancel(f1));
        env.Do(i => i.Cancel(f2));
        env.Do(i => i.Cancel(f3));
    }

    [Fact]
    public void A_canceled_touchstart_suppresses_the_compatibility_mouse_events_and_the_click()
    {
        var env = new InputEnv(Page);
        var log = Log(env, ["mousedown", "mouseup", "click", "touchend", "pointerup"], "a");
        env.Id("a").On("touchstart", e => e.PreventDefault());
        var finger = new PointerDevice("touch", 2);
        env.Do(i => i.MoveTo(finger, 30, 40));
        env.Do(i => i.Press(finger));
        env.Do(i => i.Release(finger));
        Assert.Equal(["a:pointerup", "a:touchend"], log);
    }

    [Fact]
    public void A_pointercancel_makes_a_non_cancelable_touchcancel()
    {
        var env = new InputEnv(Page);
        TouchEvent? cancel = null;
        env.Document.On("touchcancel", e => cancel = (TouchEvent)e);
        var finger = new PointerDevice("touch", 2);
        env.Do(i => i.MoveTo(finger, 30, 40));
        env.Do(i => i.Press(finger));
        env.Do(i => i.Cancel(finger));
        Assert.NotNull(cancel);
        Assert.False(cancel.Cancelable);
        Assert.Equal((0u, 1u), (cancel.Touches.Length, cancel.ChangedTouches.Length));
    }

    [Fact]
    public void Touch_events_and_touches_can_be_constructed_and_keep_the_identity_of_their_touches()
    {
        var env = new InputEnv(Page);
        Element a = env.Id("a");
        var touch = new Touch(new TouchInit { Identifier = 7, Target = a, ClientX = 5, ClientY = 6, RadiusX = 2, Force = 0.5f });
        var e = new TouchEvent("touchstart", new TouchEventInit { Touches = [touch], ChangedTouches = [touch], ShiftKey = true, Bubbles = true });
        Assert.Same(touch, e.Touches[0]);
        Assert.Same(touch, e.ChangedTouches.Item(0));
        Assert.Equal(0u, e.TargetTouches.Length);
        Assert.True(e.ShiftKey && e.GetModifierState("Shift") && !e.CtrlKey);
        Assert.Equal((7, 5d, 6d, 2f, 0.5f), (touch.Identifier, touch.ClientX, touch.ClientY, touch.RadiusX, touch.Force));
        TouchEvent? got = null;
        a.On("touchstart", x => got = (TouchEvent)x);
        Assert.True(a.DispatchEvent(e));
        Assert.Same(e, got);
        Assert.Same(a, e.Touches[0]!.Target);
        Assert.False(e.IsTrusted);
    }
}

internal static class TouchListExtensions
{
    public static IEnumerable<Touch> Items(this TouchList list)
    {
        for (uint i = 0; i < list.Length; i++)
        {
            yield return list[i]!;
        }
    }
}
