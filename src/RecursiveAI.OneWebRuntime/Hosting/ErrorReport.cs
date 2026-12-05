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

    /// <summary>Describes an exception that escaped a callback, task or script.</summary>
    /// <param name="exception">The exception; a <see cref="JsException"/> contributes its thrown value, its first script frame and its stack.</param>
    public static ErrorReport FromException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is JsException js)
        {
            string source = "";
            int line = 0;
            int column = 0;
            IReadOnlyList<StackFrameInfo> frames = js.Frames;
            if (frames.Count > 0)
            {
                StackFrameInfo f = frames[0];
                source = f.Source.Name;
                (line, column) = LineColumn(f.Source.Text, f.Span.Start);
            }
            string? stack = js.Report?.Headline;
            return new ErrorReport(js.Message) { Source = source, Line = line, Column = column, Value = js.Value, Exception = js, Stack = stack };
        }
        return new ErrorReport(exception.GetType().Name + ": " + exception.Message) { Exception = exception };
    }

    // Bounded by the source text's length: one linear scan of the text before the throw, only on the error path.
    private static (int Line, int Column) LineColumn(string text, int position)
    {
        int line = 1;
        int lineStart = 0;
        int end = Math.Min(Math.Max(position, 0), text.Length);
        for (int i = 0; i < end; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        return (line, end - lineStart + 1);
    }
}

/// <summary>The <c>ErrorEvent</c> the loop fires at the global object (HTML §8.1.4.6 step 6). Cancelable; a listener that cancels it silences the console.</summary>
public sealed class ErrorEvent : DomEvent
{
    /// <summary>Creates an <c>error</c> event for a report.</summary>
    /// <param name="report">The report the event describes.</param>
    public ErrorEvent(ErrorReport report)
        : base("error", false, true)
    {
        ArgumentNullException.ThrowIfNull(report);
        Report = report;
    }

    /// <summary>The report: message, <c>filename</c>, <c>lineno</c>, <c>colno</c> and <c>error</c> of the IDL interface.</summary>
    public ErrorReport Report { get; }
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
