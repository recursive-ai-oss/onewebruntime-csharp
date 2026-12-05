using System;
using RecursiveAI.OneWebRuntime.Proxies;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>Makes the typed argument of a proxy event from the page's event object; set by <see cref="JsEventArgs.Register{TArgs}"/>.</summary>
internal static class EventArgsFactory<TArgs>
{
    public static Func<JsHandle, TArgs>? Create;
}
