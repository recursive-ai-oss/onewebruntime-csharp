using System;
using System.Threading;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class AbortSignal : IDisposable
{
    private CancellationTokenSource? _source;

    /// <summary>
    /// A token that is cancelled when the signal aborts (at once when it already has), the C# face of DOM §3.2 aborting ongoing activity.
    /// Created on first use. The native engine has the same member, so cancellation code is the same on both backends.
    /// </summary>
    public CancellationToken Token
    {
        get
        {
            if (_source is null)
            {
                _source = new CancellationTokenSource();
                if (Aborted)
                {
                    _source.Cancel();
                }
                else
                {
                    AddEventListener("abort", new CancelOnAbort(_source), new AddEventListenerOptions { Once = true });
                }
            }
            return _source.Token;
        }
    }

    /// <summary>Releases the cancellation source behind <see cref="Token"/>; tokens already handed out stay valid.</summary>
    public void Dispose()
    {
        _source?.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class CancelOnAbort(CancellationTokenSource source) : EventListener
    {
        public void HandleEvent(Event @event) => source.Cancel();
    }
}

/// <summary>A cancellation token as an <see cref="AbortSignal"/>, for passing a C# cancellation to a web API that takes a signal (the browser backend only).</summary>
public static class CancellationTokenExtensions
{
    /// <summary>A signal that aborts when <paramref name="token"/> is cancelled (at once when it already is).</summary>
    /// <param name="token">The token.</param>
    /// <returns>The signal.</returns>
    public static AbortSignal ToAbortSignal(this CancellationToken token)
    {
        var controller = new AbortController();
        if (token.IsCancellationRequested)
        {
            controller.Abort();
        }
        else
        {
            token.Register(static state => ((AbortController)state!).Abort(), controller);
        }
        return controller.Signal;
    }
}
