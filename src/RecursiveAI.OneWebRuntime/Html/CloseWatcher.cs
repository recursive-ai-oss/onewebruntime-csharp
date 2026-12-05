using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>CloseWatcher</c> (HTML "Close requests and close watchers"): a page's handler for the platform's close request (the Escape key, a back
/// gesture). The newest watcher is asked first; a watcher that is closed or destroyed stops receiving requests.
/// </summary>
/// <remarks>
/// Deviations: the specification puts watchers created without a user activation into the previous watcher's group, so that one request closes
/// them together; here every watcher is its own group, and the <c>cancel</c> event is always cancelable (the specification makes it cancelable
/// only when the page has a history-action activation).
/// </remarks>
public partial class CloseWatcher
{
    private Document _document = null!;
    private bool _active;
    private bool _runningCancel;

    /// <summary>Position in the document's one stack of things that answer close requests (shared with dialogs and popovers).</summary>
    internal long Order { get; private set; }

    private partial void Construct(CloseWatcherOptions? options)
    {
        DomHost host = DomHost.Ambient ?? throw new InvalidOperationException("No document is current on this thread. Create the watcher inside a task of the document's event loop, or call ScriptingContext.MakeCurrent().");
        _document = host.Wrap(host.Document.Root) as Document ?? throw WebErrors.Dom("The document is not fully active.", "InvalidStateError");
        // HTML "create a close watcher": an aborted signal makes a watcher that was never registered.
        AbortSignal? signal = options?.Signal;
        if (signal is { Aborted: true })
        {
            return;
        }
        _active = true;
        Order = _document.NextShowOrder();
        _document.CloseWatchers.Add(this);
        signal?.AddAlgorithm(Destroy);
    }

    /// <summary><c>requestClose()</c>: fires a cancelable <c>cancel</c> event and, unless it is canceled, closes the watcher (HTML "request to close").</summary>
    public virtual partial void RequestClose()
    {
        if (!_active || _runningCancel)
        {
            return;
        }
        _runningCancel = true;
        bool proceed;
        try
        {
            proceed = Fire.Simple(this, "cancel", cancelable: true);
        }
        finally
        {
            _runningCancel = false;
        }
        if (proceed)
        {
            Close();
        }
    }

    /// <summary><c>close()</c>: destroys the watcher and fires <c>close</c>, without a <c>cancel</c> event (HTML "close").</summary>
    public virtual partial void Close()
    {
        if (!_active)
        {
            return;
        }
        Destroy();
        Fire.Simple(this, "close");
    }

    /// <summary><c>destroy()</c>: the watcher stops receiving close requests and fires nothing.</summary>
    public virtual partial void Destroy()
    {
        if (_active)
        {
            _active = false;
            _document.CloseWatchers.Remove(this);
        }
    }
}
