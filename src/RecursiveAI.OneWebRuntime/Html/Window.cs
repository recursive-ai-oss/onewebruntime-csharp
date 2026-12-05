using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The timer, microtask, animation-frame and error-reporting members of <c>Window</c> (HTML §8.6 "Timers", §8.7 "Microtask queuing",
/// §8.9 "Animation frames", §8.1.4.6 "report an exception"), over the document's <see cref="ScriptingContext"/>.
/// </summary>
public partial class Window
{
    private ScriptingContext? _scripting;

    /// <summary>Creates the window of a script environment.</summary>
    /// <param name="scripting">The environment whose loop, timers and frames this window exposes.</param>
    internal Window(ScriptingContext scripting)
        : this()
    {
        _scripting = scripting;
    }

    /// <summary>The script environment behind this window.</summary>
    /// <exception cref="InvalidOperationException">The window was created without one.</exception>
    public ScriptingContext Scripting => _scripting ?? throw new InvalidOperationException("This Window has no script environment.");

    /// <summary><c>setTimeout</c> with a C# callback (HTML §8.6): runs <paramref name="handler"/> once after <paramref name="timeout"/> milliseconds.</summary>
    /// <param name="handler">What to run, on the event-loop thread, as a timer task.</param>
    /// <param name="timeout">The delay in milliseconds; negative counts as zero.</param>
    /// <returns>The handle for <see cref="ClearTimeout(int)"/>.</returns>
    public int SetTimeout(Action handler, int timeout = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Scripting.Timers.SetTimeout(handler, timeout);
    }

    /// <summary><c>setInterval</c> with a C# callback (HTML §8.6): runs <paramref name="handler"/> repeatedly.</summary>
    /// <param name="handler">What to run each time.</param>
    /// <param name="timeout">The delay between runs in milliseconds; negative counts as zero.</param>
    /// <returns>The handle for <see cref="ClearInterval(int)"/>.</returns>
    public int SetInterval(Action handler, int timeout = 0)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return Scripting.Timers.SetInterval(handler, timeout);
    }

    /// <summary><c>requestIdleCallback</c> (W3C Cooperative Scheduling of Background Tasks, section 4.1): runs <paramref name="callback"/> in an idle period.</summary>
    /// <param name="callback">Receives the idle deadline.</param>
    /// <param name="options">When <see cref="IdleRequestOptions.Timeout"/> is positive, the callback runs by then even if the loop is busy.</param>
    /// <returns>The handle for <see cref="CancelIdleCallback"/>.</returns>
    public virtual partial uint RequestIdleCallback(IdleRequestCallback callback, IdleRequestOptions? options)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (uint)Scripting.Idle.Request(d => callback(d), options?.Timeout ?? 0);
    }

    /// <summary><c>cancelIdleCallback</c>: cancels a request that has not run.</summary>
    /// <param name="handle">The handle <see cref="RequestIdleCallback(IdleRequestCallback, IdleRequestOptions?)"/> returned.</param>
    public virtual partial void CancelIdleCallback(uint handle) => Scripting.Idle.Cancel((int)Math.Min(handle, int.MaxValue));

    /// <summary>Cancels a timer set by <c>setTimeout</c> (HTML §8.6 "clearTimeout"). An unknown handle does nothing.</summary>
    /// <param name="id">The handle.</param>
    public virtual partial void ClearTimeout(int id) => Scripting.Timers.Clear(id);

    /// <summary>Cancels a timer set by <c>setInterval</c>. An unknown handle does nothing.</summary>
    /// <param name="id">The handle.</param>
    public virtual partial void ClearInterval(int id) => Scripting.Timers.Clear(id);

    /// <summary>HTML §8.7 <c>queueMicrotask</c>: queues <paramref name="callback"/> on the loop's one microtask queue; an exception it throws is reported.</summary>
    /// <param name="callback">The callback.</param>
    public virtual partial void QueueMicrotask(VoidFunction callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        Scripting.Loop.QueueMicrotask(() => callback());
    }

    /// <summary>HTML §8.9 <c>requestAnimationFrame</c>: runs <paramref name="callback"/> in the next rendering update.</summary>
    /// <param name="callback">Receives the frame timestamp in milliseconds.</param>
    /// <returns>The handle for <see cref="CancelAnimationFrame"/>.</returns>
    public virtual partial uint RequestAnimationFrame(FrameRequestCallback callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (uint)Scripting.Frames.Request(t => callback(t));
    }

    /// <summary>HTML §8.9 <c>cancelAnimationFrame</c>. An unknown handle does nothing.</summary>
    /// <param name="handle">The handle.</param>
    public virtual partial void CancelAnimationFrame(uint handle) => Scripting.Frames.Cancel((int)Math.Min(handle, int.MaxValue));

    /// <summary>HTML §8.1.4.6 <c>reportError</c>: reports <paramref name="e"/> as an uncaught exception without throwing it.</summary>
    /// <param name="e">The error: an <see cref="Exception"/> or any value.</param>
    public virtual partial void ReportError(object? e)
    {
        // A script value keeps its identity in the event's error attribute (HTML §8.1.4.6 step 6: the thrown value, not its text).
        JsValue? thrown = e switch { JsValue v => v, JsObject o => JsValue.FromObject(o), _ => null };
        Scripting.Loop.ReportException(e is Exception ex
            ? ErrorReport.FromException(ex)
            : thrown is { } value
                ? new ErrorReport(Scripting.Realm.Js.ToDisplayString(value)) { Value = value }
                : new ErrorReport(Convert.ToString(e, System.Globalization.CultureInfo.InvariantCulture) ?? "null"));
    }
}
