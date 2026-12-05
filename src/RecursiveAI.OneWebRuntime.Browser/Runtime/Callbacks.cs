using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.JavaScript;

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
    private static readonly List<Action<object?[]>> s_table = [];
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

    internal static JSObject Make(Action<object?[]> action)
    {
        s_table.Add(action);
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

    // The page function packs the id and the kind of each of its first two arguments into one number (see makeFunction in the bridge).
    private static void Dispatch(int code, JSObject? first, JSObject? second) =>
        s_table[code >> 4]([Unbox(first, code & 3), Unbox(second, (code >> 2) & 3)]);

    private static object? Unbox(JSObject? value, int kind) => kind switch
    {
        0 => value,
        1 => value?.GetPropertyAsDouble("v"),
        2 => value?.GetPropertyAsString("v"),
        _ => value?.GetPropertyAsBoolean("v"),
    };
}
