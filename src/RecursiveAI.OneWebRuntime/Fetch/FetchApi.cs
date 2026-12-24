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
            // The fetch runs "in parallel": its first step is a networking task, so the promise never settles inside the call to fetch().
            await context.SwitchToLoopAsync().ConfigureAwait(false);
            FetchResponseData response = await context.OnLoop(FetchEngine.FetchAsync(context, data, controller)).ConfigureAwait(false);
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

    /// <summary>The exception a promise rejects with for an abort reason: the reason itself when it is an exception.</summary>
    internal static Exception ReasonException(object? reason) => reason as Exception ?? new AbortReasonException(reason);
}
