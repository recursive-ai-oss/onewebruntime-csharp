using System;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// Runs a host storage call to completion from code that must stay synchronous (the engine's storage algorithms run inside a task of
/// the event loop and cannot yield). The in-memory resolver completes at once; a host whose areas are truly asynchronous blocks the
/// loop thread for the call, which is why such a host should keep its areas small and local.
/// </summary>
internal static class StorageWait
{
    /// <summary>Waits for <paramref name="task"/> and returns its result.</summary>
    public static T Run<T>(ValueTask<T> task)
    {
        return task.IsCompleted ? task.GetAwaiter().GetResult() : task.AsTask().GetAwaiter().GetResult();
    }

    /// <summary>Waits for <paramref name="task"/>.</summary>
    public static void Run(ValueTask task)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
        }
        else
        {
            task.AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Returns true when a blob with exactly this name exists in the area.</summary>
    public static bool Exists(IStorageArea area, string name)
    {
        var e = area.ListAsync(name, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
        try
        {
            while (Run(e.MoveNextAsync()))
            {
                if (string.Equals(e.Current, name, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }
        finally
        {
            Run(e.DisposeAsync());
        }
    }
}
