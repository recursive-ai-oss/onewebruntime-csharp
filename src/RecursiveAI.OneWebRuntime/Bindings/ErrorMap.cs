using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>Maps exceptions from behaviour code to the errors script sees (DESIGN "Errors across the boundary").</summary>
internal static class ErrorMap
{
    /// <summary>
    /// The script exception for a C# exception thrown by behaviour, or null when the engine's own mapping should apply (it keeps the .NET type and stack):
    /// a <see cref="DomException"/> becomes its <c>DOMException</c> object, an <see cref="ArgumentException"/> a <c>TypeError</c>.
    /// </summary>
    public static JsException? Map(WebRealm realm, Exception e)
    {
        switch (e)
        {
            case JsException:
                return null;
            case DomException d:
                return new JsException(realm.Wrap(d.Value));
            case ArgumentOutOfRangeException r:
                return realm.Js.NewException("RangeError", r.Message);
            case ArgumentException a:
                return realm.Js.NewException("TypeError", a.Message);
            default:
                return null;
        }
    }

    /// <summary>The script value a rejected promise carries for <paramref name="e"/>.</summary>
    public static JsValue RejectionValue(WebRealm realm, Exception e)
    {
        if (e is AggregateException { InnerExceptions.Count: 1 } agg)
        {
            e = agg.InnerExceptions[0];
        }
        switch (e)
        {
            case JsException js:
                return js.Value;
            case JsRejectedException rejected:
                return rejected.Reason;
            case Streams.StreamRejectedException stream:
                return Out.Any(realm, stream.Reason);
        }
        if (Map(realm, e) is { } mapped)
        {
            return mapped.Value;
        }
        if (e is OperationCanceledException)
        {
            return realm.Wrap(new DomException("The operation was aborted.", "AbortError").Value);
        }
        return realm.Js.NewError("Error", e.GetType().FullName + ": " + e.Message);
    }
}
