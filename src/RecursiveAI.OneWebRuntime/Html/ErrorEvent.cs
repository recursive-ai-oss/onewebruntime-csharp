using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>HTML §8.1.7.2 <c>ErrorEvent</c>: the event fired at the global object when an exception is reported (§8.1.4.6 "report an exception").</summary>
public partial class ErrorEvent
{
    private string _message = "";
    private string _filename = "";
    private uint _lineno;
    private uint _colno;
    private object? _error;

    private partial void Construct(string type, ErrorEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _message = eventInitDict?.Message ?? "";
        _filename = eventInitDict?.Filename ?? "";
        _lineno = eventInitDict?.Lineno ?? 0;
        _colno = eventInitDict?.Colno ?? 0;
        _error = eventInitDict?.Error;
    }

    /// <summary>Makes the event for a report: cancelable, not bubbling (§8.1.4.6 step 6).</summary>
    internal static ErrorEvent FromReport(ErrorReport report)
    {
        var e = new ErrorEvent();
        e.Inner = new DomEvent("error", false, true, false);
        e.Inner.HostData = e;
        e._message = report.Message;
        e._filename = report.Source;
        e._lineno = (uint)Math.Max(0, report.Line);
        e._colno = (uint)Math.Max(0, report.Column);
        e._typeErrorMessage = (report.Exception as RecursiveAI.OneHtml.Mutation.DomException) is { Kind: RecursiveAI.OneHtml.Mutation.DomExceptionKind.TypeError } te ? te.Message : null;
        e._error = report.Value is { } thrown ? thrown : (report.Exception as Dom.DomException)?.Value;
        return e;
    }

    /// <summary>The thrown script value, or null; what script reads as <c>error</c>.</summary>
    private string? _typeErrorMessage;

    /// <summary>The error as a script value in <paramref name="realm"/>: a thrown value as is, a DOM exception wrapped, and a TypeError the mutable layer raised made in the realm.</summary>
    internal JsValue ErrorValueIn(Hosting.WebRealm realm) => _typeErrorMessage is { } m && _error is null ? realm.Js.NewException("TypeError", m).Value : _error switch { JsValue v => realm.Localize is { } localize ? localize(v) : v, null => JsValue.Null, PlatformObject p => realm.Wrap(p), _ => JsValue.Null };

    /// <summary>Implements <c>message</c>.</summary>
    public virtual partial string Message => _message;

    /// <summary>Implements <c>filename</c>.</summary>
    public virtual partial string Filename => _filename;

    /// <summary>Implements <c>lineno</c>.</summary>
    public virtual partial uint Lineno => _lineno;

    /// <summary>Implements <c>colno</c>.</summary>
    public virtual partial uint Colno => _colno;

    /// <summary>Implements <c>error</c>: the thrown value; for an event made by script or C#, the value given in the init dictionary.</summary>
    public virtual partial object? Error => _error;
}
