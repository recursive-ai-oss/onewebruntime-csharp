using System;
using System.Threading;
using OneRender.Interaction;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>Modifier keys held while input is given.</summary>
[Flags]
public enum InputModifiers
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Alt (Option).</summary>
    Alt = 1,

    /// <summary>Control.</summary>
    Control = 2,

    /// <summary>Meta (Command, Windows).</summary>
    Meta = 4,

    /// <summary>Shift.</summary>
    Shift = 8,
}

/// <summary>A pointer button.</summary>
public enum PointerButton
{
    /// <summary>The main (usually left) button; <c>button</c> 0.</summary>
    Primary = 0,

    /// <summary>The auxiliary (middle) button; <c>button</c> 1.</summary>
    Auxiliary = 1,

    /// <summary>The secondary (right) button; <c>button</c> 2.</summary>
    Secondary = 2,
}

/// <summary>
/// Gives a document input the way a user does: pointer, wheel, keys, typed text and IME composition. The renderer decides what is under
/// the pointer, which events fire in which order and what the default actions are; this class only turns requests such as "click this
/// element" or "type this text" into the renderer's inputs and keeps the host's clock on them. Used by tests, headless hosts and
/// native text input.
/// </summary>
/// <remarks>
/// <para>Every call runs synchronously: the events it causes are dispatched before it returns, listeners run inside it, and the
/// document's edits are committed by the event loop when the surrounding task ends. Call it from the event-loop thread, as a task
/// (for example <c>UserInteraction</c>), so that microtasks of the listeners run at the end.</para>
/// <para>Keys carry the <c>key</c> and <c>code</c> of a US keyboard layout. Typing a character sends <c>keydown</c> and <c>keyup</c> for
/// it; the renderer inserts the text between them. An upper-case letter is sent with Shift held.</para>
/// <para>The renderer's input state (hover, press, click counts) belongs to the page of the layout provider; use one
/// <see cref="PageInput"/> per provider.</para>
/// </remarks>
public sealed class PageInput
{
    private readonly OneRenderLayoutProvider _provider;
    private readonly IClock _clock;
    private double _x;
    private double _y;
    private bool _positioned;
    private MouseButtons _buttons;

    /// <summary>Creates the input source of a document's layout.</summary>
    /// <param name="provider">The provider made for the document by <see cref="OneRenderLayoutFactory"/>.</param>
    /// <param name="clock">The host clock that stamps events and measures double-click intervals; use the one the document's host has.</param>
    public PageInput(OneRenderLayoutProvider provider, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(clock);
        _provider = provider;
        _clock = clock;
    }

    /// <summary>The pointer's position in viewport CSS pixels after the last pointer call.</summary>
    public (double X, double Y) PointerPosition => (_x, _y);

    private InteractivePage Page => _provider.Page;

    // The time the page stamps events with: relative to the document's time origin, as performance.now() is (DOM §2.2 timeStamp).
    private double Now => Math.Max(0, _clock.MonotonicMilliseconds - _provider.TimeOrigin);

    // ---- pointer ----

    /// <summary>Moves the pointer to a viewport position: boundary events and <c>pointermove</c>/<c>mousemove</c> follow.</summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened, as the renderer reports it.</returns>
    public InputOutcome MoveTo(double x, double y, InputModifiers modifiers = InputModifiers.None) =>
        // A pointer that is already there does not move (user agents report no motion), so no event fires.
        _positioned && x == _x && y == _y ? InputOutcome.None : Pointer(PointerAction.Move, x, y, 0, modifiers);

    /// <summary>Moves the pointer to the centre of the element's border box.</summary>
    /// <param name="element">A rendered element.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome MoveTo(Element element, InputModifiers modifiers = InputModifiers.None)
    {
        (double x, double y) = Centre(element);
        return MoveTo(x, y, modifiers);
    }

    /// <summary>Presses a pointer button at the pointer's position (<c>pointerdown</c>, <c>mousedown</c>, then focus).</summary>
    /// <param name="button">The button.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome PressButton(PointerButton button = PointerButton.Primary, InputModifiers modifiers = InputModifiers.None)
    {
        _buttons |= Bit(button);
        return Pointer(PointerAction.Down, _x, _y, (int)button, modifiers);
    }

    /// <summary>Releases a pointer button (<c>pointerup</c>, <c>mouseup</c>, <c>click</c> or <c>auxclick</c>, <c>dblclick</c>).</summary>
    /// <param name="button">The button.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome ReleaseButton(PointerButton button = PointerButton.Primary, InputModifiers modifiers = InputModifiers.None)
    {
        _buttons &= ~Bit(button);
        return Pointer(PointerAction.Up, _x, _y, (int)button, modifiers);
    }

    /// <summary>Cancels the press in progress, as the system does when it takes the pointer (<c>pointercancel</c>).</summary>
    /// <returns>What happened.</returns>
    public InputOutcome CancelPointer()
    {
        _buttons = MouseButtons.None;
        return Pointer(PointerAction.Cancel, _x, _y, 0, InputModifiers.None);
    }

    /// <summary>Clicks at a viewport position: move, then press and release <paramref name="count"/> times.</summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="button">The button.</param>
    /// <param name="count">1 for a click, 2 for a double click.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened over the whole gesture.</returns>
    public InputOutcome ClickAt(double x, double y, PointerButton button = PointerButton.Primary, int count = 1, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        InputOutcome outcome = MoveTo(x, y, modifiers);
        for (int i = 0; i < count; i++)
        {
            outcome |= PressButton(button, modifiers);
            outcome |= ReleaseButton(button, modifiers);
        }
        return outcome;
    }

    /// <summary>Clicks the centre of an element's border box. Whatever covers that point gets the click, as for a user.</summary>
    /// <param name="element">A rendered element.</param>
    /// <param name="button">The button.</param>
    /// <param name="count">1 for a click, 2 for a double click.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Click(Element element, PointerButton button = PointerButton.Primary, int count = 1, InputModifiers modifiers = InputModifiers.None)
    {
        (double x, double y) = Centre(element);
        return ClickAt(x, y, button, count, modifiers);
    }

    /// <summary>Turns the wheel at a viewport position (a <c>wheel</c> event, then scrolling unless a listener cancels it).</summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="deltaX">Horizontal delta in CSS pixels.</param>
    /// <param name="deltaY">Vertical delta in CSS pixels; positive scrolls down.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Wheel(double x, double y, double deltaX, double deltaY, InputModifiers modifiers = InputModifiers.None)
    {
        (_x, _y) = (x, y);
        _positioned = true;
        _provider.UpdateFrames();
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.HandleWheel(new WheelInput { X = x, Y = y, DeltaX = deltaX, DeltaY = deltaY, Buttons = _buttons, Modifiers = Map(modifiers), Time = Now }, _provider.Stop);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        _provider.TouchFrames();
        return o;
    }

    // ---- pen and touch ----

    /// <summary>
    /// Moves a pen or touch pointer. A pen hovers, so a move without contact fires boundary and move events; a touch cannot hover (Pointer
    /// Events §11.3), so a move of a finger that is not down only changes where its next contact lands.
    /// </summary>
    /// <param name="device">The pointer.</param>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome MoveTo(PointerDevice device, double x, double y, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(device);
        bool moved = x != device.X || y != device.Y;
        device.X = x;
        device.Y = y;
        if (device.IsTouch && device.Buttons == MouseButtons.None)
        {
            return InputOutcome.None;
        }
        return moved || !device.Positioned ? Send(device, PointerAction.Move, 0, modifiers) : InputOutcome.None;
    }

    /// <summary>Puts a pen or touch pointer in contact at its position (<c>pointerdown</c>; a touch also fires its touch events), or presses a button of the pen.</summary>
    /// <param name="device">The pointer.</param>
    /// <param name="button">The button: primary for contact, secondary for the pen barrel, auxiliary for the eraser.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Press(PointerDevice device, PointerButton button = PointerButton.Primary, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Buttons |= Bit(button);
        return Send(device, PointerAction.Down, (int)button, modifiers);
    }

    /// <summary>Lifts a pen or touch pointer (<c>pointerup</c>, then the click of a tap) or releases a pen button.</summary>
    /// <param name="device">The pointer.</param>
    /// <param name="button">The button released.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Release(PointerDevice device, PointerButton button = PointerButton.Primary, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Buttons &= ~Bit(button);
        return Send(device, PointerAction.Up, (int)button, modifiers);
    }

    /// <summary>Cancels a pen or touch pointer as the system does when it takes the contact (<c>pointercancel</c>).</summary>
    /// <param name="device">The pointer.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Cancel(PointerDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Buttons = MouseButtons.None;
        return Send(device, PointerAction.Cancel, 0, InputModifiers.None);
    }

    /// <summary>Takes a pen out of range of the screen, or ends a mouse-less hover (<c>pointerout</c>, <c>pointerleave</c>).</summary>
    /// <param name="device">The pointer.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Leave(PointerDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.Buttons = MouseButtons.None;
        return Send(device, PointerAction.Leave, 0, InputModifiers.None);
    }

    private InputOutcome Send(PointerDevice d, PointerAction action, int button, InputModifiers modifiers)
    {
        if (action == PointerAction.Down)
        {
            _provider.PointerPressed();
        }

        d.Positioned = true;
        _provider.UpdateFrames();
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.HandlePointer(new PointerInput
            {
                Action = action,
                X = d.X,
                Y = d.Y,
                Button = button,
                Buttons = d.Buttons,
                Modifiers = Map(modifiers),
                Time = Now,
                PointerId = d.PointerId,
                PointerType = d.PointerType,
                Pressure = d.Pressure,
                Width = d.Width,
                Height = d.Height,
                TiltX = d.TiltX,
                TiltY = d.TiltY,
                Twist = d.Twist,
                TangentialPressure = d.TangentialPressure,
                NotPrimary = !d.IsPrimary,
            }, _provider.Stop);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        _provider.TouchFrames();
        return o;
    }

    private InputOutcome Pointer(PointerAction action, double x, double y, int button, InputModifiers modifiers)
    {
        if (action == PointerAction.Down)
        {
            _provider.PointerPressed();
        }

        (_x, _y) = (x, y);
        _positioned = true;
        _provider.UpdateFrames();
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.HandlePointer(new PointerInput
            {
                Action = action,
                X = x,
                Y = y,
                Button = button,
                Buttons = _buttons,
                Modifiers = Map(modifiers),
                Time = Now,
            }, _provider.Stop);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        _provider.TouchFrames();
        if (button == (int)PointerButton.Primary)
        {
            FullscreenButton(action, x, y);
        }

        return o;
    }

    // The video whose full-screen button the pointer went down on.
    private Element? _fullscreenPressed;

    // A press and release on the built-in full-screen button: the engine's own control, so no page script stands between.
    private void FullscreenButton(PointerAction action, double x, double y)
    {
        if (action == PointerAction.Down)
        {
            _fullscreenPressed = _provider.FullscreenButtonAt(x, y);
        }
        else if (action == PointerAction.Up && _fullscreenPressed is { } pressed)
        {
            _fullscreenPressed = null;
            if (ReferenceEquals(_provider.FullscreenButtonAt(x, y), pressed))
            {
                Html.Fullscreen.ControlPressed(pressed);
            }
        }
    }

    private static (double X, double Y) Centre(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var r = element.GetBoundingClientRect();
        double x = 0, y = 0;
        // An element of a frame's document is measured in that frame; input is given in the top viewport.
        if (element.Ctx.Scripting?.Navigable is { Parent: not null } frame && frame.TryGetContentRect(out double left, out double top, out _, out _))
        {
            (x, y) = (left, top);
        }
        return (x + r.X + r.Width / 2, y + r.Y + r.Height / 2);
    }

    private static MouseButtons Bit(PointerButton b) => b switch
    {
        PointerButton.Primary => MouseButtons.Primary,
        PointerButton.Auxiliary => MouseButtons.Auxiliary,
        _ => MouseButtons.Secondary,
    };

    // ---- keyboard ----

    /// <summary>Presses and releases a key: <c>keydown</c>, the edit or default action, <c>keyup</c>.</summary>
    /// <param name="key">The <c>key</c> value: a character such as <c>a</c>, or a name such as <c>Enter</c>, <c>Tab</c>, <c>Backspace</c>, <c>ArrowLeft</c>.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome PressKey(string key, InputModifiers modifiers = InputModifiers.None)
    {
        InputOutcome o = KeyDown(key, modifiers);
        return o | KeyUp(key, modifiers);
    }

    /// <summary>Presses a key down (<c>keydown</c>, and what the key does).</summary>
    /// <param name="key">The <c>key</c> value.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <param name="repeat">True for an auto-repeat of a key that is still down.</param>
    /// <returns>What happened.</returns>
    public InputOutcome KeyDown(string key, InputModifiers modifiers = InputModifiers.None, bool repeat = false) => Key(true, key, modifiers, repeat);

    /// <summary>Releases a key (<c>keyup</c>).</summary>
    /// <param name="key">The <c>key</c> value.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome KeyUp(string key, InputModifiers modifiers = InputModifiers.None) => Key(false, key, modifiers, false);

    /// <summary>Presses and releases a physical key, as <see cref="PressKey(string, InputModifiers)"/> does.</summary>
    /// <param name="key">The <c>key</c> value.</param>
    /// <param name="code">The <c>code</c> value of the key pressed; empty for none.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome PressKey(string key, string code, InputModifiers modifiers = InputModifiers.None)
    {
        InputOutcome o = KeyDown(key, code, modifiers);
        return o | KeyUp(key, code, modifiers);
    }

    /// <summary>Presses a physical key down.</summary>
    /// <param name="key">The <c>key</c> value.</param>
    /// <param name="code">The <c>code</c> value of the key pressed; empty for none.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <param name="repeat">Whether the key is held and repeating.</param>
    /// <returns>What happened.</returns>
    public InputOutcome KeyDown(string key, string code, InputModifiers modifiers = InputModifiers.None, bool repeat = false)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Key(true, key, modifiers, repeat, code);
    }

    /// <summary>Releases a physical key.</summary>
    /// <param name="key">The <c>key</c> value.</param>
    /// <param name="code">The <c>code</c> value of the key released; empty for none.</param>
    /// <param name="modifiers">Keys held.</param>
    /// <returns>What happened.</returns>
    public InputOutcome KeyUp(string key, string code, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Key(false, key, modifiers, false, code);
    }

    private InputOutcome Key(bool down, string key, InputModifiers modifiers, bool repeat, string? code = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _provider.UpdateFrames();
        OneRenderLayoutProvider target = _provider.KeyTarget(tab: key == "Tab");
        InputOutcome o;
        if (!target.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = target.Page.HandleKey(new KeyInput
            {
                Down = down,
                Key = key,
                Code = code ?? CodeOf(key),
                Repeat = repeat,
                Modifiers = Map(modifiers),
                Time = Now,
            }, target.Stop);
        }
        catch (OperationCanceledException) when (target.Stopped)
        {
            return InputOutcome.None;
        }
        Keyed(target);
        _provider.TouchFrames();
        return o;
    }

    private void Keyed(OneRenderLayoutProvider target)
    {
        if (!ReferenceEquals(target, _provider))
        {
            target.Touched();
        }

        _provider.Touched();
    }

    /// <summary>Types text into the focused element one character at a time, each as a key press.</summary>
    /// <param name="text">The text; characters outside the Basic Multilingual Plane are sent as one key whose <c>key</c> is the pair of code units.</param>
    /// <param name="modifiers">Keys held while typing; Shift is added for upper-case letters.</param>
    /// <returns>What happened.</returns>
    public InputOutcome TypeText(string text, InputModifiers modifiers = InputModifiers.None)
    {
        ArgumentNullException.ThrowIfNull(text);
        InputOutcome o = InputOutcome.None;
        for (int i = 0; i < text.Length; i++)
        {
            string key = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? text.Substring(i++, 2) : text[i].ToString();
            InputModifiers m = key.Length == 1 && char.IsUpper(key[0]) ? modifiers | InputModifiers.Shift : modifiers;
            o |= PressKey(key, m);
        }
        return o;
    }

    /// <summary>
    /// Inserts text as the system's text input does, with no key events: <c>beforeinput</c> and <c>input</c> of type <c>insertText</c>
    /// (what an on-screen keyboard or a paste of plain text does).
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>What happened.</returns>
    public InputOutcome InsertText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _provider.UpdateFrames();
        OneRenderLayoutProvider target = _provider.KeyTarget(tab: false);
        InputOutcome o;
        if (!target.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = target.Page.InsertText(text, Now, target.Stop);
        }
        catch (OperationCanceledException) when (target.Stopped)
        {
            return InputOutcome.None;
        }
        Keyed(target);
        _provider.TouchFrames();
        return o;
    }

    // ---- IME composition ----

    /// <summary>Starts an IME composition in the focused text control: <c>compositionstart</c>.</summary>
    /// <returns>What happened.</returns>
    public InputOutcome BeginComposition()
    {
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.CompositionStart(Now);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        return o;
    }

    /// <summary>Shows new preedit text: <c>compositionupdate</c>, and <c>beforeinput</c> and <c>input</c> of type <c>insertCompositionText</c>.</summary>
    /// <param name="preedit">The text being composed.</param>
    /// <param name="caret">The caret inside the preedit, or -1 for its end.</param>
    /// <returns>What happened.</returns>
    public InputOutcome UpdateComposition(string preedit, int caret = -1)
    {
        ArgumentNullException.ThrowIfNull(preedit);
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.CompositionUpdate(preedit, caret, time: Now, cancellationToken: _provider.Stop);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        return o;
    }

    /// <summary>Ends the composition with the final text: <c>compositionend</c>, and the committing <c>input</c>.</summary>
    /// <param name="committed">The text that stays; empty cancels the composition.</param>
    /// <returns>What happened.</returns>
    public InputOutcome CommitComposition(string committed)
    {
        ArgumentNullException.ThrowIfNull(committed);
        InputOutcome o;
        if (!_provider.Ready())
        {
            return InputOutcome.None;
        }

        try
        {
            o = Page.CompositionEnd(committed, Now, _provider.Stop);
        }
        catch (OperationCanceledException) when (_provider.Stopped)
        {
            return InputOutcome.None;
        }
        _provider.Touched();
        return o;
    }

    /// <summary>True while a composition is in progress in the focused control.</summary>
    public bool IsComposing => Page.IsComposing;

    // ---- shared ----

    private static KeyModifiers Map(InputModifiers m) =>
        ((m & InputModifiers.Alt) != 0 ? KeyModifiers.Alt : 0) | ((m & InputModifiers.Control) != 0 ? KeyModifiers.Control : 0)
        | ((m & InputModifiers.Meta) != 0 ? KeyModifiers.Meta : 0) | ((m & InputModifiers.Shift) != 0 ? KeyModifiers.Shift : 0);

    // The physical key of a US layout for a key value (UI Events code values); empty when the key has no single physical key.
    private static string CodeOf(string key)
    {
        if (key.Length == 1)
        {
            char c = key[0];
            if (c is >= 'a' and <= 'z')
            {
                return "Key" + char.ToUpperInvariant(c);
            }
            if (c is >= 'A' and <= 'Z')
            {
                return "Key" + c;
            }
            if (c is >= '0' and <= '9')
            {
                return "Digit" + c;
            }
            return c switch
            {
                ' ' => "Space",
                '-' or '_' => "Minus",
                '=' or '+' => "Equal",
                ',' or '<' => "Comma",
                '.' or '>' => "Period",
                '/' or '?' => "Slash",
                ';' or ':' => "Semicolon",
                '\'' or '"' => "Quote",
                '`' or '~' => "Backquote",
                '[' or '{' => "BracketLeft",
                ']' or '}' => "BracketRight",
                '\\' or '|' => "Backslash",
                ')' => "Digit0",
                '!' => "Digit1",
                '@' => "Digit2",
                '#' => "Digit3",
                '$' => "Digit4",
                '%' => "Digit5",
                '^' => "Digit6",
                '&' => "Digit7",
                '*' => "Digit8",
                '(' => "Digit9",
                _ => string.Empty,
            };
        }
        return key switch
        {
            "Control" => "ControlLeft",
            "Shift" => "ShiftLeft",
            "Alt" => "AltLeft",
            "Meta" => "MetaLeft",
            _ => key.Length > 1 && char.IsLetter(key[0]) ? key : string.Empty,
        };
    }
}

/// <summary>
/// A pen or touch pointer a host drives through <see cref="PageInput"/>: its identity and the contact properties that every event of it
/// carries (Pointer Events §4.1). Make one per finger or pen and reuse it for the whole gesture; <see cref="PageInput"/> keeps its position and
/// buttons here.
/// </summary>
public sealed class PointerDevice
{
    /// <summary>Creates a pointer.</summary>
    /// <param name="pointerType"><c>pen</c> or <c>touch</c>.</param>
    /// <param name="pointerId">Its <c>pointerId</c>; 1 is the mouse's, so use 2 or more. Unique among the pointers down at once.</param>
    public PointerDevice(string pointerType, int pointerId)
    {
        ArgumentNullException.ThrowIfNull(pointerType);
        if (pointerType is not ("pen" or "touch" or "mouse"))
        {
            throw new ArgumentException("The pointer type must be mouse, pen or touch.", nameof(pointerType));
        }
        PointerType = pointerType;
        PointerId = pointerId;
    }

    /// <summary><c>pen</c>, <c>touch</c> or <c>mouse</c>.</summary>
    public string PointerType { get; }

    /// <summary>The <c>pointerId</c>.</summary>
    public int PointerId { get; }

    /// <summary>Contact width in CSS pixels; 0 means 1.</summary>
    public double Width { get; set; }

    /// <summary>Contact height in CSS pixels; 0 means 1.</summary>
    public double Height { get; set; }

    /// <summary>Pressure, 0 to 1; 0 lets the renderer choose (0.5 while in contact).</summary>
    public double Pressure { get; set; }

    /// <summary>Pen tilt around the Y axis in degrees, -90 to 90.</summary>
    public double TiltX { get; set; }

    /// <summary>Pen tilt around the X axis in degrees, -90 to 90.</summary>
    public double TiltY { get; set; }

    /// <summary>Pen rotation in degrees, 0 to 359.</summary>
    public double Twist { get; set; }

    /// <summary>Pen barrel pressure, -1 to 1.</summary>
    public double TangentialPressure { get; set; }

    /// <summary>False for the second and later fingers of a multi-touch gesture: only the primary pointer of a type fires compatibility mouse events. Default true.</summary>
    public bool IsPrimary { get; set; } = true;

    /// <summary>The pointer's viewport x after the last call.</summary>
    public double X { get; internal set; }

    /// <summary>The pointer's viewport y after the last call.</summary>
    public double Y { get; internal set; }

    internal bool Positioned { get; set; }

    internal MouseButtons Buttons { get; set; }

    internal bool IsTouch => PointerType == "touch";
}
