using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// What "report an exception" (HTML §8.1.4.6) is given: the error and where it came from. Built from a script exception with
/// <see cref="FromException"/>, or by hand for a value that was not thrown (a rejected module graph, a failed script fetch).
/// </summary>
public sealed class ErrorReport
{
    /// <summary>Creates a report.</summary>
    /// <param name="message">The error message, as the <c>message</c> of the <c>error</c> event.</param>
    public ErrorReport(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Message = message;
    }

    /// <summary>The message text.</summary>
    public string Message { get; }

    /// <summary>The script's URL or name, or empty when unknown.</summary>
    public string Source { get; init; } = "";

    /// <summary>The 1-based line of the throw, or 0 when unknown.</summary>
    public int Line { get; init; }

    /// <summary>The 1-based column of the throw, or 0 when unknown.</summary>
    public int Column { get; init; }

    /// <summary>The thrown script value (<c>ErrorEvent.error</c>), when the error came from script.</summary>
    public JsValue? Value { get; init; }

    /// <summary>The .NET exception that carried the error, when there was one. Its stack is kept for the console.</summary>
    public Exception? Exception { get; init; }

    /// <summary>The script stack text of the error, when known.</summary>
    public string? Stack { get; init; }

    // The report of a value given to reportError. Its text is the value's string conversion, which runs script and can throw (a toString that
    // throws, an array nested too deeply to join): the value is still the one reported, with a plain text.
    internal static ErrorReport FromValue(JsRealm realm, JsValue value)
    {
        string message;
        try
        {
            message = realm.ToDisplayString(value);
        }
        catch (Exception e) when (e is JsException or JsLimitException)
        {
            message = "Uncaught exception";
        }
        return new ErrorReport(message) { Value = value };
    }

    /// <summary>Describes an exception that escaped a callback, task or script.</summary>
    /// <param name="exception">The exception; a <see cref="JsException"/> contributes its thrown value, its first script frame and its stack.</param>
    public static ErrorReport FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Create(exception, null);
    }

    // A module that threw reaches us as a rejected promise; the promise knows where.
    internal static ErrorReport FromRejection(JsValue reason, JsPromise promise) => Create(new JsException(reason), promise.ThrowSite);

    // Where the console puts a rejection nothing handles. Browsers put an error object where it was made, whichever script rejected with it,
    // and any other value where it was rejected.
    internal static StackFrameInfo? PositionOfRejection(JsValue reason, StackFrameInfo? rejected) =>
        JsRealm.TryGetErrorPosition(reason, out StackFrameInfo made) ? made : rejected;

    private static ErrorReport Create(Exception exception, StackFrameInfo? site)
    {
        if (exception is JsException js)
        {
            // As browsers do for an uncaught error object: where it was made when the same script threw it, and otherwise (it was made in
            // another script, or in eval code) where it was thrown.
            site ??= js.ThrowSite;
            if (JsRealm.TryGetErrorPosition(js.Value, out StackFrameInfo made) && (site is null || ReferenceEquals(made.Source, site.Source)))
            {
                site = made;
            }
            string source = site?.Source.Name ?? "";
            int line = site?.Position.Line ?? 0;
            int column = site?.Position.Column ?? 0;
            string? stack = js.Report?.Headline;
            // A thrown DOMException reads as its name and message, as when the platform itself throws it.
            string message = js.Value is { } value && WebRealm.TryUnwrap<Dom.DOMException>(value, out Dom.DOMException thrown) ? thrown.Name + ": " + thrown.Message : js.Message;
            return new ErrorReport(message) { Source = source, Line = line, Column = column, Value = js.Value, Exception = js, Stack = stack };
        }
        if (exception is RecursiveAI.OneHtml.Mutation.DomException mutable && mutable.Kind != RecursiveAI.OneHtml.Mutation.DomExceptionKind.TypeError)
        {
            exception = Dom.DomException.Translate(mutable);
        }
        if (exception is Dom.DomException dom)
        {
            // The error event's error is the DOMException object itself (HTML §8.1.4.6 step 6), so script can read its name.
            return new ErrorReport(dom.Name + ": " + dom.Message) { Exception = exception };
        }
        return new ErrorReport(exception.GetType().Name + ": " + exception.Message) { Exception = exception };
    }
}

/// <summary>The <c>PromiseRejectionEvent</c> (HTML §8.1.7.3): <c>unhandledrejection</c> and <c>rejectionhandled</c>.</summary>
public sealed class PromiseRejectionEvent : DomEvent
{
    /// <summary>Creates the event.</summary>
    /// <param name="type"><c>unhandledrejection</c> or <c>rejectionhandled</c>.</param>
    /// <param name="promise">The rejected promise.</param>
    /// <param name="reason">The rejection reason.</param>
    public PromiseRejectionEvent(string type, JsObject promise, JsValue reason)
        : base(type, false, type == "unhandledrejection")
    {
        Promise = promise;
        Reason = reason;
    }

    /// <summary>The promise.</summary>
    public JsObject Promise { get; }

    /// <summary>The reason it was rejected with.</summary>
    public JsValue Reason { get; }
}
