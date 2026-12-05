using System;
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
        InputOutcome o = Page.HandleWheel(new WheelInput { X = x, Y = y, DeltaX = deltaX, DeltaY = deltaY, Buttons = _buttons, Modifiers = Map(modifiers), Time = _clock.MonotonicMilliseconds });
        _provider.Touched();
        return o;
    }

    private InputOutcome Pointer(PointerAction action, double x, double y, int button, InputModifiers modifiers)
    {
        (_x, _y) = (x, y);
        _positioned = true;
        InputOutcome o = Page.HandlePointer(new PointerInput
        {
            Action = action,
            X = x,
            Y = y,
            Button = button,
            Buttons = _buttons,
            Modifiers = Map(modifiers),
            Time = _clock.MonotonicMilliseconds,
        });
        _provider.Touched();
        return o;
    }

    private static (double X, double Y) Centre(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var r = element.GetBoundingClientRect();
        return (r.X + r.Width / 2, r.Y + r.Height / 2);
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

    private InputOutcome Key(bool down, string key, InputModifiers modifiers, bool repeat)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        InputOutcome o = Page.HandleKey(new KeyInput
        {
            Down = down,
            Key = key,
            Code = CodeOf(key),
            Repeat = repeat,
            Modifiers = Map(modifiers),
            Time = _clock.MonotonicMilliseconds,
        });
        _provider.Touched();
        return o;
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
        InputOutcome o = Page.InsertText(text, _clock.MonotonicMilliseconds);
        _provider.Touched();
        return o;
    }

    // ---- IME composition ----

    /// <summary>Starts an IME composition in the focused text control: <c>compositionstart</c>.</summary>
    /// <returns>What happened.</returns>
    public InputOutcome BeginComposition()
    {
        InputOutcome o = Page.CompositionStart(_clock.MonotonicMilliseconds);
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
        InputOutcome o = Page.CompositionUpdate(preedit, caret, time: _clock.MonotonicMilliseconds);
        _provider.Touched();
        return o;
    }

    /// <summary>Ends the composition with the final text: <c>compositionend</c>, and the committing <c>input</c>.</summary>
    /// <param name="committed">The text that stays; empty cancels the composition.</param>
    /// <returns>What happened.</returns>
    public InputOutcome CommitComposition(string committed)
    {
        ArgumentNullException.ThrowIfNull(committed);
        InputOutcome o = Page.CompositionEnd(committed, _clock.MonotonicMilliseconds);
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
