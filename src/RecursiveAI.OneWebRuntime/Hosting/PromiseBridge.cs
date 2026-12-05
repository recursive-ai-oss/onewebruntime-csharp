using System;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// A promise a script rejected, seen from C#. The rejection reason is kept as the script value; the message is its description.
/// A <see cref="Task"/> made from a rejected promise faults with this exception, unless the reason is a platform exception object
/// (a <c>DOMException</c>), in which case it faults with that exception's C# type.
/// </summary>
public sealed class JsRejectedException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">The value the promise was rejected with.</param>
    /// <param name="message">The reason as text.</param>
    public JsRejectedException(JsValue reason, string message)
        : base(message)
    {
        Reason = reason;
    }

    /// <summary>The value the promise was rejected with.</summary>
    public JsValue Reason { get; }
}

/// <summary>
/// An <c>AbortSignal</c> seen from C#: implemented by the generated <c>AbortSignal</c> class so a signal and a
/// <see cref="CancellationToken"/> are two views of the same cancellation.
/// </summary>
public interface IAbortSignalSource
{
    /// <summary>True once the signal has aborted (DOM "signal aborted").</summary>
    bool Aborted { get; }

    /// <summary>The abort reason: a <c>DOMException</c> named <c>AbortError</c> unless one was given.</summary>
    object? Reason { get; }

    /// <summary>A token that cancels when the signal aborts. For a token that cannot cancel, this is <see cref="CancellationToken.None"/>.</summary>
    CancellationToken Token { get; }
}

/// <summary>
/// How <see cref="Task"/> and script promises map onto each other, the shape generated bindings and hand-written APIs both use.
/// </summary>
/// <remarks>
/// <para><b>Task to promise.</b> A web API that returns <c>Promise&lt;T&gt;</c> is a C# method that returns <c>Task&lt;T&gt;</c>. In script
/// the call returns a promise that settles on the event loop: fulfilled with the converted result, or rejected as below. A method that throws
/// before returning a task rejects the promise instead of throwing, as Web IDL requires for promise-returning operations.</para>
/// <para><b>Rejection and exception mapping.</b> A task faulted with a <c>DOMException</c> rejects with that exception's wrapper; with a
/// <see cref="JsException"/> rejects with its script value; with an <see cref="OperationCanceledException"/> rejects with the signal's
/// reason when the cancellation came from an abort signal, else a <c>DOMException</c> named <c>AbortError</c>; with any other exception
/// rejects with a script <c>Error</c> whose message names the .NET type and which keeps the .NET stack. A promise rejected with a platform
/// exception object faults the task with that object's C# exception; with any other value, with <see cref="JsRejectedException"/>.</para>
/// <para><b>Cancellation.</b> An <c>AbortSignal</c> argument becomes a <see cref="CancellationToken"/> through <see cref="IAbortSignalSource.Token"/>,
/// and a C# <see cref="CancellationToken"/> becomes an <c>AbortSignal</c> that aborts when the token cancels.</para>
/// <para><b>Ordering.</b> A task's continuation on the loop's context runs as a task of the source the API names; the promise's reactions
/// then run in the microtask checkpoint that follows, in spec order.</para>
/// </remarks>
public interface IPromiseBridge
{
    /// <summary>Returns a script promise that settles with the task's outcome.</summary>
    /// <param name="realm">The realm the promise belongs to.</param>
    /// <param name="task">The operation.</param>
    /// <param name="convert">Converts the result to a script value.</param>
    /// <param name="source">The task source the settling is queued on.</param>
    /// <param name="signal">The abort signal the operation was started with, so a cancellation rejects with the signal's reason.</param>
    JsValue ToPromise<T>(WebRealm realm, Task<T> task, Func<WebRealm, T, JsValue> convert, TaskSource source, IAbortSignalSource? signal = null);

    /// <summary>Returns a script promise that settles with a task that has no result: fulfilled with <c>undefined</c>.</summary>
    JsValue ToPromise(WebRealm realm, Task task, TaskSource source, IAbortSignalSource? signal = null);

    /// <summary>Returns a task that completes with the script promise's outcome; a non-promise value completes it at once.</summary>
    /// <param name="realm">The realm the promise belongs to.</param>
    /// <param name="promiseOrValue">A promise, a thenable or any value.</param>
    /// <param name="cancellationToken">Cancels the wait (the promise itself keeps going); the task then ends cancelled.</param>
    Task<JsValue> ToTask(WebRealm realm, JsValue promiseOrValue, CancellationToken cancellationToken = default);
}
