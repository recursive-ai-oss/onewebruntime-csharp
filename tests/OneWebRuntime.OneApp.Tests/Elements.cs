using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Proxies;

namespace RecursiveAI.OneWebRuntime.OneApp.Tests;

/// <summary>A typed proxy the way the generator writes one: properties go to the script element.</summary>
[JsElement("x-player")]
public sealed class PlayerElement : HTMLElement
{
    public string? Label
    {
        get => JsBridge.Get<string?>(this, "label");
        set => JsBridge.Set(this, "label", value);
    }

    public double Level
    {
        get => JsBridge.Get<double>(this, "level");
        set => JsBridge.Set(this, "level", value);
    }

    public bool Muted
    {
        get => JsBridge.Get<bool>(this, "muted");
        set => JsBridge.Set(this, "muted", value);
    }
}

/// <summary>A typed proxy that records its disposal: OneApp disposes it when its element leaves the document.</summary>
[JsElement("x-row")]
public sealed class RowElement : HTMLElement, IDisposable
{
    public bool Disposed { get; private set; }

    public void Dispose()
    {
        Disposed = true;
    }
}

internal static class Registration
{
    private static int s_done;

    /// <summary>Registers the proxies' tags once for the process, as generated code does from a module initializer.</summary>
    public static void Ensure()
    {
        if (Interlocked.Exchange(ref s_done, 1) == 0)
        {
            JsElementRegistry.Register("x-player", static () => new PlayerElement());
            JsElementRegistry.Register("x-row", static () => new RowElement());
        }
    }
}
