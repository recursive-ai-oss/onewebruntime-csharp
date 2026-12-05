using System.Threading;

namespace RecursiveAI.OneWebRuntime.Dom;

/// <summary>Conversions between <see cref="AbortSignal"/> and <see cref="CancellationToken"/> (DOM §3.1 aborting ongoing activity).</summary>
public static class AbortSignalExtensions
{
    /// <summary>A token that is cancelled when <paramref name="signal"/> aborts (at once when it already has).</summary>
    /// <param name="signal">The signal.</param>
    /// <returns>The token.</returns>
    public static CancellationToken ToCancellationToken(this AbortSignal signal)
    {
        System.ArgumentNullException.ThrowIfNull(signal);
        var source = new CancellationTokenSource();
        if (signal.Aborted)
        {
            source.Cancel();
        }
        else
        {
            signal.AddEventListener("abort", new CancelOnAbort(source), new AddEventListenerOptions { Once = true });
        }
        return source.Token;
    }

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
            // The registration lives as long as the token's source, which is what keeps the controller alive for the caller.
            token.Register(static state => ((AbortController)state!).Abort(), controller);
        }
        return controller.Signal;
    }

    private sealed class CancelOnAbort(CancellationTokenSource source) : EventListener
    {
        public void HandleEvent(Event @event) => source.Cancel();
    }
}
