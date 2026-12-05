using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The browsing-context members of <c>Window</c> (HTML §7.2, §7.3): a window that is its own <c>window</c>, <c>self</c>, <c>frames</c>, <c>top</c>
/// and <c>parent</c>, because the environment has one top-level browsing context and no child contexts yet, and the timer methods that take
/// a function or a string (§8.6).
/// </summary>
public partial class Window
{
    private string _name = "";
    private string _status = "";
    private object? _opener;

    internal override DomHost? Context => _scripting?.Dom;

    /// <summary>Implements <c>window</c>: this window (HTML §7.2.2.1; script sees its WindowProxy).</summary>
    public virtual partial Window WindowProxy => this;

    /// <summary>Implements <c>self</c>.</summary>
    public virtual partial Window Self => this;

    /// <summary>Implements <c>frames</c>: this window, the proxy of the browsing context's own window.</summary>
    public virtual partial Window Frames => this;

    /// <summary>Implements <c>top</c>: this window; a top-level browsing context is its own top.</summary>
    public virtual partial Window? Top => this;

    /// <summary>Implements <c>parent</c>: this window for a top-level browsing context (§7.3.3).</summary>
    public virtual partial Window? Parent => this;

    /// <summary>Implements <c>length</c>: the number of child browsing contexts, always 0 for now.</summary>
    public virtual partial uint Length => 0;

    /// <summary>Implements <c>frameElement</c>: null for a top-level browsing context.</summary>
    public virtual partial Element? FrameElement => null;

    /// <summary>Implements <c>closed</c>.</summary>
    public virtual partial bool Closed => false;

    /// <summary>Implements <c>document</c>.</summary>
    /// <exception cref="InvalidOperationException">The script environment was made without a document.</exception>
    public virtual partial Document Document => Context?.DocumentObject ?? throw new InvalidOperationException("This window has no document.");

    /// <summary>Implements <c>name</c>: the browsing context name.</summary>
    public virtual partial string Name
    {
        get => _name;
        set => _name = value ?? "";
    }

    /// <summary>Implements <c>status</c>.</summary>
    public virtual partial string Status
    {
        get => _status;
        set => _status = value ?? "";
    }

    /// <summary>Implements <c>opener</c>: null (no auxiliary browsing contexts yet); a value set by script is kept.</summary>
    public virtual partial object? Opener
    {
        get => _opener;
        set => _opener = value;
    }

    /// <summary>Implements <c>event</c> (the current event, DOM §2.2 legacy): not tracked yet, so undefined as outside a dispatch.</summary>
    public virtual partial Event? Event => null;

    /// <summary>Implements <c>origin</c>.</summary>
    public virtual partial string Origin => Scripting.Environment.Origin;

    /// <summary>Implements <c>isSecureContext</c> (Secure Contexts §3.1 for a top-level document: https, or a local host).</summary>
    public virtual partial bool IsSecureContext => Scripting.DocumentUrl is { } u && (u.Scheme == Uri.UriSchemeHttps || u.IsLoopback || u.Scheme == Uri.UriSchemeFile);

    /// <summary>Implements <c>crossOriginIsolated</c>: false until COOP and COEP are enforced.</summary>
    public virtual partial bool CrossOriginIsolated => false;

    /// <summary>Implements <c>originAgentCluster</c>.</summary>
    public virtual partial bool OriginAgentCluster => false;

    /// <summary>Implements <c>close()</c>: a top-level context the script did not open is not closed (§7.3.3 step 4), so nothing happens.</summary>
    public virtual partial void Close()
    {
    }

    /// <summary>Implements <c>stop()</c>: nothing is loading.</summary>
    public virtual partial void Stop()
    {
    }

    /// <summary>Implements <c>focus()</c>.</summary>
    public virtual partial void Focus()
    {
    }

    /// <summary>Implements <c>blur()</c>.</summary>
    public virtual partial void Blur()
    {
    }

    /// <summary>Implements <c>open()</c>: popups are not supported, so it returns null (§7.3.3, popup blocked).</summary>
    public virtual partial Window? Open(string url, string target, string features) => null;

    /// <summary>Implements <c>alert()</c>: there is no dialog, so nothing happens (§7.4.2 step 1: the user agent may skip).</summary>
    public virtual partial void Alert()
    {
    }

    /// <summary>Implements <c>alert(message)</c>.</summary>
    public virtual partial void Alert(string message)
    {
    }

    /// <summary>Implements <c>confirm(message)</c>: false, as when the user dismisses it.</summary>
    public virtual partial bool Confirm(string message) => false;

    /// <summary>Implements <c>prompt(message, default)</c>: null, as when the user dismisses it.</summary>
    public virtual partial string? Prompt(string message, string @default) => null;

    /// <summary>Implements <c>print()</c>.</summary>
    public virtual partial void Print()
    {
    }

    /// <summary>Implements <c>captureEvents()</c> (obsolete: does nothing).</summary>
    public virtual partial void CaptureEvents()
    {
    }

    /// <summary>Implements <c>releaseEvents()</c> (obsolete: does nothing).</summary>
    public virtual partial void ReleaseEvents()
    {
    }

    /// <summary>Implements the named property getter (§7.3.3 "named access on the Window object"): the element of the document with that id, or null.</summary>
    public virtual partial object this[string name] => (object?)Context?.DocumentObject.GetElementById(name)!;

    /// <summary>Implements <c>setTimeout(handler, timeout, ...arguments)</c> (§8.6): a function is called with the arguments, a string is run as a classic script.</summary>
    public virtual partial int SetTimeout(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetTimeout(TimerCallback(handler, arguments), timeout);

    /// <summary>Implements <c>setInterval(handler, timeout, ...arguments)</c> (§8.6).</summary>
    public virtual partial int SetInterval(Union<string, Function> handler, int timeout, params IReadOnlyList<object?> arguments) =>
        Scripting.Timers.SetInterval(TimerCallback(handler, arguments), timeout);

    private Action TimerCallback(Union<string, Function> handler, IReadOnlyList<object?> arguments)
    {
        if (handler.Is2)
        {
            Function f = handler.As2();
            object?[] saved = [.. arguments];
            return () => f(saved);
        }
        // HTML §8.6 step 7.2: a string handler is compiled and run as a script.
        string text = handler.As1();
        return () => Scripting.Realm.Js.Evaluate(text, "timer handler");
    }
}
