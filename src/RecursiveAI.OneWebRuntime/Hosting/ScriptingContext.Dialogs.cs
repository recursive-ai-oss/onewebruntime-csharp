using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.ConsoleApi;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>Script dialogs, and ending a page that waits in one.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The source has no timer or wait handle to release, and TerminateScript may run at any time.")]
public sealed partial class ScriptingContext
{
    // Never disposed: TerminateScript may be called from any thread at any time.
    private readonly CancellationTokenSource _terminated = new();

    // Cancelled once the document's script has ended for good.
    internal CancellationToken Terminated => _terminated.Token;

    // Cancelled when the document ends: by TerminateScript, when it is discarded, or with the document that embeds it. The layout
    // provider gives it to every call into the renderer that can take long. Never disposed, as above.
    private readonly CancellationTokenSource _layoutStop = new();
    private CancellationTokenRegistration _embedderStop;

    internal CancellationToken LayoutStop => _layoutStop.Token;

    // A frame's layout also ends with the layout of the document around it.
    private void StopLayoutWith(ScriptingContext embedder) =>
        _embedderStop = embedder.LayoutStop.UnsafeRegister(static s => ((CancellationTokenSource)s!).Cancel(), _layoutStop);

    private void StopLayout()
    {
        _embedderStop.Dispose();
        _layoutStop.Cancel();
    }

    /// <summary>
    /// Ends this document's script for good, from any thread: a host closing a page calls it. A pending dialog is abandoned, running script
    /// stops, and nothing of the document runs again. Its layout, and that of its frames, stops too: one under way is left
    /// unfinished, and queries answer as for a document without layout. Workers are not touched (<see cref="TerminateWorkers"/>, on the loop thread).
    /// </summary>
    public void TerminateScript()
    {
        // The engine first, so script woken by the cancellation is already stopped.
        Engine.Terminate();
        _layoutStop.Cancel();
        _terminated.Cancel();
    }

    /// <summary>Above zero while the document's <c>beforeunload</c>, <c>pagehide</c> or <c>unload</c> listeners run: no dialogs then (HTML "cannot show simple dialogs").</summary>
    internal int DialogsBlocked { get; set; }

        private bool _printing;

    // HTML "window print steps": what print() in script does.
    internal void Print()
    {
        if (_host.Print is not { } print || _terminated.IsCancellationRequested || DialogsBlocked > 0 || (Sandbox & Navigation.SandboxFlags.Modals) != 0
            || (Navigable is { } shown && (shown.IsDetached || !ReferenceEquals(shown.ActiveContext, this))))
        {
            return;
        }

        Print(() =>
        {
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            Loop.SuspendWatchdog(true);
            try
            {
                print(this);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Console.Error(["The print handler failed: " + e.Message]);
            }
            finally
            {
                Loop.SuspendWatchdog(false);
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        });
    }

    /// <summary>
    /// The user asked to print (HTML "printing steps"): <c>beforeprint</c> at this window and its frames, then <paramref name="print"/>, which takes the host's
    /// copy, then <c>afterprint</c>. A <c>print()</c> from those events is ignored, and so is this call while a print of the window is under way.
    /// Call it on the page's event-loop thread.
    /// </summary>
    /// <param name="print">The host's printing.</param>
    public void Print(Action print)
    {
        ArgumentNullException.ThrowIfNull(print);
        if (_printing || Navigable is { Top.Printing: true })
        {
            return;
        }

        SetPrinting(true);
        try
        {
            var windows = new List<ScriptingContext> { this };
            for (int i = 0; i < windows.Count; i++)
            {
                if (windows[i].Navigable is { } navigable)
                {
                    foreach (Navigation.Navigable child in navigable.Children)
                    {
                        windows.Add(child.ActiveContext);
                    }
                }
            }

            FirePrintEvent(windows, "beforeprint");
            try
            {
                print();
            }
            finally
            {
                FirePrintEvent(windows, "afterprint");
            }
        }
        finally
        {
            SetPrinting(false);
        }
    }

    // One print at a time for a window and its frames.
    private void SetPrinting(bool value)
    {
        _printing = value;
        if (Navigable is { } navigable)
        {
            navigable.Top.Printing = value;
        }
    }

    private static void FirePrintEvent(List<ScriptingContext> windows, string type)
    {
        foreach (ScriptingContext window in windows)
        {
            if (!window.IsDiscarded)
            {
                using IDisposable scope = window.MakeCurrent();
                Html.Fire.Dispatch(window.GlobalObject, new Dom.Event(type));
            }
        }
    }

    internal ScriptDialogAnswer ShowDialog(ScriptDialogKind kind, string message, string defaultValue)
    {
        if (_host.Dialogs is not { } handler || LeftBehind || _terminated.IsCancellationRequested || DialogsBlocked > 0 || (Sandbox & Navigation.SandboxFlags.Modals) != 0)
        {
            return default;
        }

        message = message.ReplaceLineEndings("\n");
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        Loop.SuspendWatchdog(true);
        try
        {
            var dialog = new ScriptDialog(kind, message, defaultValue, _documentUrl);
            return handler.ShowAsync(dialog, _terminated.Token).AsTask().WaitAsync(_terminated.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return default;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The host's fault, not the page's: no error event.
            Console.Error(["The dialog handler failed: " + e.Message]);
            return default;
        }
        finally
        {
            Loop.SuspendWatchdog(false);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }
}
