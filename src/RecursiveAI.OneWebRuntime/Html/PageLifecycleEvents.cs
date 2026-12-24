using System;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary><c>PageTransitionEvent</c> (HTML §7.4.? "unload a document", "completely finish loading"): <c>pageshow</c> and <c>pagehide</c>.</summary>
public partial class PageTransitionEvent
{
    private bool _persisted;

    private partial void Construct(string type, PageTransitionEventInit? eventInitDict)
    {
        ArgumentNullException.ThrowIfNull(type);
        Inner = new DomEvent(type, eventInitDict?.Bubbles ?? false, eventInitDict?.Cancelable ?? false, eventInitDict?.Composed ?? false);
        Inner.HostData = this;
        _persisted = eventInitDict?.Persisted ?? false;
    }

    /// <summary>Whether the document comes from, or goes to, a back/forward cache. Always false unless the constructor says so: there is no such cache.</summary>
    public virtual partial bool Persisted => _persisted;
}

/// <summary><c>BeforeUnloadEvent</c> (HTML §7.4.? "prompt to unload a document"): the cancelable event fired at a window before its document is replaced.</summary>
/// <remarks>Script cancels it with <c>preventDefault()</c> or by returning a value from an <c>onbeforeunload</c> handler, or by setting <c>returnValue</c> to a string that is not empty.</remarks>
public partial class BeforeUnloadEvent
{
    /// <summary>Makes the trusted <c>beforeunload</c> event the engine fires; the interface has no constructor of its own in script.</summary>
    internal static BeforeUnloadEvent Create()
    {
        var e = new BeforeUnloadEvent();
        e.Inner = new DomEvent("beforeunload", false, true, false);
        e.Inner.HostData = e;
        return e.Trust();
    }

    private string _returnValue = string.Empty;

    /// <summary>The string <c>returnValue</c>, which takes the place of the boolean one of <see cref="Dom.Event"/>.</summary>
    public new virtual partial string ReturnValue
    {
        get => _returnValue;
        set => _returnValue = value;
    }
}
