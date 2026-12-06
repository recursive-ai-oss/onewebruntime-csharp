using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// The calls the typed proxies make into the page, with the page's errors mapped to .NET exceptions (<see cref="PageErrors"/>) the way the
/// platform members' calls are, and with the await of a page promise keeping the async frames of the awaiting call.
/// </summary>
internal static class PageCalls
{
    internal static object? Get(JSObject target, string name)
    {
        try
        {
            return Interop.Get(target, name);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static void Set(JSObject target, string name, object? value)
    {
        try
        {
            Interop.Set(target, name, value);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static object? Invoke(JSObject target, string name, object?[] args)
    {
        try
        {
            return Interop.Invoke(target, name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static async Task<object?> InvokeAsync(JSObject target, string name, object?[] args)
    {
        try
        {
            return await Interop.InvokeAsync(target, name, args).ConfigureAwait(true);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static object? Call(JSObject function, object?[] args)
    {
        try
        {
            return Interop.Call(function, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static async Task<object?> CallAsync(JSObject function, object?[] args)
    {
        try
        {
            return await Interop.CallAsync(function, args).ConfigureAwait(true);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }

    internal static JSObject ConstructWith(JSObject constructor, object?[] args)
    {
        try
        {
            return Interop.ConstructWith(constructor, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } mapped)
        {
            throw mapped;
        }
    }
}
