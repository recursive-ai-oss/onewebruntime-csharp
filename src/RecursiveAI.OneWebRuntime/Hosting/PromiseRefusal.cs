using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Hosting;

// A promise that is refused from the start is rejected by the time the caller has it, ahead of promises settled after it.
internal static class Refused
{
    public static Task<T> With<T>(Exception reason)
    {
        var refused = new TaskCompletionSource<T>(ImmediatePromiseState.Instance);
        refused.SetException(reason);
        return refused.Task;
    }
}
