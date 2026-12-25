using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>The <c>fetch()</c> method (Fetch Standard §5.6) over <see cref="FetchEngine"/>.</summary>
internal static class FetchApi
{
    /// <summary>
    /// Fetch §5.6 "fetch(input, init)": builds a <see cref="Request"/>, starts the fetch in a networking task and settles the returned task
    /// from a networking task. Rejects with the signal's abort reason when the signal aborts, and with a <c>TypeError</c> on a network error.
    /// </summary>
    internal static Task<Response> FetchAsync(Union<Request, string> input, RequestInit? init)
    {
        WebContext context = WebContext.Current;
        Request request;
        try
        {
            request = new Request(input, init);
        }
        catch (Exception e)
        {
            return Task.FromException<Response>(e);
        }

        AbortSignal signal = request.Signal;
        if (signal.Aborted)
        {
            return Task.FromException<Response>(ReasonException(signal.Reason));
        }

        FetchRequestData data = request.Data.Copy();
        data.Origin = context.Origin;
        if (data.Keepalive && !context.TryReserveKeepalive(KeepaliveLength(data)))
        {
            return Task.FromException<Response>(new ArgumentException("Failed to fetch", new InvalidOperationException("The bodies of the keepalive requests under way would pass 64 KiB.")));
        }

        FetchController controller = new();
        TaskCompletionSource<Response> completion = new();
        signal.AddAlgorithm(() =>
        {
            controller.Abort(signal.Reason);
            completion.TrySetException(ReasonException(signal.Reason));
        });
        _ = RunAsync(context, data, controller, completion);
        return completion.Task;
    }

    internal static async Task RunAsync(WebContext context, FetchRequestData data, FetchController controller, TaskCompletionSource<Response> completion)
    {
        try
        {
            FetchResponseData response;
            if (data.Keepalive)
            {
                // Asked for inside the call: a page that is being left has no later task, and the request must be made with its origin,
                // cookies and policies. What follows (a preflight, redirects) goes on after it has gone.
                WebContext.SetOutlivesDocument(true);
                try
                {
                    response = await context.OnLoop(FetchEngine.FetchAsync(context, data, controller)).ConfigureAwait(false);
                }
                finally
                {
                    context.ReleaseKeepalive(KeepaliveLength(data));
                    WebContext.SetOutlivesDocument(false);
                }

                // Nobody is left to tell; a kept page hears when it is shown again.
                if (context.IsLeft)
                {
                    return;
                }

                if (context.IsKept)
                {
                    await context.SwitchToLoopAsync().ConfigureAwait(false);
                }
            }
            else
            {
                // The fetch runs "in parallel": its first step is a networking task, so the promise never settles inside the call to fetch().
                await context.SwitchToLoopAsync().ConfigureAwait(false);
                response = await context.OnLoop(FetchEngine.FetchAsync(context, data, controller)).ConfigureAwait(false);
            }

            await context.BehindDocumentLoadAsync();
            if (controller.IsAborted)
            {
                completion.TrySetException(ReasonException(controller.Reason));
            }
            else if (response.IsNetworkError)
            {
                // Scripts compare the message with the one browsers use; the reason stays on the inner exception for the host.
                completion.TrySetException(new ArgumentException("Failed to fetch", new InvalidOperationException(response.ErrorMessage)));
            }
            else
            {
                completion.TrySetResult(Response.FromData(response));
            }
        }
        catch (Exception e)
        {
            completion.TrySetException(controller.IsAborted ? ReasonException(controller.Reason) : e);
        }
    }

    // The length a request counts against the keepalive limit; a keepalive body is never a stream.
    internal static long KeepaliveLength(FetchRequestData data) => data.Body?.Bytes?.Length ?? 0;

    /// <summary>The exception a promise rejects with for an abort reason: the reason itself when it is an exception.</summary>
    internal static Exception ReasonException(object? reason) => reason as Exception ?? new AbortReasonException(reason);
}
