using System;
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

    /// <summary>
    /// Ends this document's script for good, from any thread: a host closing a page calls it. A pending dialog is abandoned, running script
    /// stops, and nothing of the document runs again. Workers are not touched (<see cref="TerminateWorkers"/>, on the loop thread).
    /// </summary>
    public void TerminateScript()
    {
        // The engine first, so script woken by the cancellation is already stopped.
        Engine.Terminate();
        _terminated.Cancel();
    }

    /// <summary>Above zero while the document's <c>beforeunload</c>, <c>pagehide</c> or <c>unload</c> listeners run: no dialogs then (HTML "cannot show simple dialogs").</summary>
    internal int DialogsBlocked { get; set; }

    internal ScriptDialogAnswer ShowDialog(ScriptDialogKind kind, string message, string defaultValue)
    {
        if (_host.Dialogs is not { } handler || _terminated.IsCancellationRequested || DialogsBlocked > 0 || (Sandbox & Navigation.SandboxFlags.Modals) != 0)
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
