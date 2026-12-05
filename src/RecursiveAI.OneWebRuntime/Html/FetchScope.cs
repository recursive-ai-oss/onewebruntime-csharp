using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Html;

public partial class Window
{
    /// <summary>
    /// Starts a fetch (Fetch Standard §5.6) and returns a task for the response: it completes once the response headers arrived, or faults with a
    /// <c>TypeError</c> for a network error or with the abort reason when the request's signal aborts.
    /// </summary>
    /// <remarks>Threading: event-loop thread; the task completes in a networking task of the loop.</remarks>
    public virtual partial Task<RecursiveAI.OneWebRuntime.Fetch.Response> Fetch(Union<RecursiveAI.OneWebRuntime.Fetch.Request, string> input, RecursiveAI.OneWebRuntime.Fetch.RequestInit? init) =>
        RecursiveAI.OneWebRuntime.Fetch.FetchApi.FetchAsync(input, init);
}

public partial class WorkerGlobalScope
{
    /// <summary>Starts a fetch; see <see cref="Window"/>.</summary>
    public virtual partial Task<RecursiveAI.OneWebRuntime.Fetch.Response> Fetch(Union<RecursiveAI.OneWebRuntime.Fetch.Request, string> input, RecursiveAI.OneWebRuntime.Fetch.RequestInit? init) =>
        RecursiveAI.OneWebRuntime.Fetch.FetchApi.FetchAsync(input, init);
}
