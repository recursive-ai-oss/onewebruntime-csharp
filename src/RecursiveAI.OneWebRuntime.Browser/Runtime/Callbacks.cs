using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// C# code the page can call: each delegate or listener gets a number and a page function that reports that number and the call's
/// arguments back through one dispatcher. The page never holds a C# object, only the number.
/// </summary>
/// <remarks>
/// A callback stays registered for the life of the program: the page may call it at any time and has no way to tell C# it dropped it. An
/// <see cref="Dom.EventListener"/> is registered once however many times it is added.
/// </remarks>
internal static class Callbacks
{
    private static readonly List<Func<object?[], object?>> s_table = [];
    private static readonly ConditionalWeakTable<Dom.EventListener, JSObject> s_listeners = [];
    private static bool s_installed;

    internal static void Install()
    {
        if (!s_installed)
        {
            s_installed = true;
            Interop.SetDispatcher(Dispatch);
        }
    }

    /// <summary>A page function that runs <paramref name="action"/> with the call's arguments and returns nothing.</summary>
    internal static JSObject Make(Action<object?[]> action) => Make(args =>
    {
        action(args);
        return null;
    });

    /// <summary>
    /// A page function that runs <paramref name="function"/> with all the call's arguments and returns its result to the page. The result is
    /// already in the page's terms (a number, string, boolean, page object, or a <see cref="Task"/> the page sees as a promise).
    /// </summary>
    internal static JSObject Make(Func<object?[], object?> function)
    {
        s_table.Add(function);
        return Interop.MakeFunction(s_table.Count - 1);
    }

    internal static JSObject ForListener(Dom.EventListener listener)
    {
        if (!s_listeners.TryGetValue(listener, out var function))
        {
            function = Make(args =>
            {
                // DOM §2.10 inner invoke: the listener is called with the event.
                if (args.Length > 0 && args[0] is JSObject raw)
                {
                    listener.HandleEvent((Dom.Event)Js.Wrap(raw));
                }
            });
            s_listeners.Add(listener, function);
        }
        return function;
    }

    // The page function passes its id and all its arguments as one array (see makeFunction in the bridge) and returns what this returns.
    // A .NET exception reaches the page as an Error whose message is the exception's full text, type and stack included (a call from script
    // into C# keeps its .NET stack), and a failed task rejects the promise the page got with the same text.
    private static object? Dispatch(int id, JSObject arguments)
    {
        try
        {
            object? result = s_table[id](Interop.ToAnyArray(arguments));
            return result switch
            {
                null => null,
                Task task => Reject(task),
                _ => Js.Arg(result),
            };
        }
        catch (Exception e) when (e is not JSException)
        {
            throw new JSException(PageErrors.Text(e));
        }
    }

    private static async Task<object?> Reject(Task task)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (Exception e) when (e is not JSException)
        {
            throw new JSException(PageErrors.Text(e));
        }
        // Only a Task<object?> carries a value to the page; the generated callers convert a typed result before they return it.
        return task is Task<object?> any ? any.Result : null;
    }
}
