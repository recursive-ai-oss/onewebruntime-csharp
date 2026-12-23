using System;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>A page asked for a new top-level window: a link or form with a <c>target</c> that names none, or <c>window.open</c>.</summary>
/// <param name="Source">The window or frame whose document asked; the new window's <c>opener</c>. <see cref="Navigable.Top"/> is the tab it is in.</param>
/// <param name="Url">Where the new window goes first, or null when it stays <c>about:blank</c>.</param>
/// <param name="Name">The window name it gets; empty for <c>_blank</c>.</param>
public sealed record WindowOpenRequest(Navigable Source, Uri? Url, string Name)
{
    /// <summary>The new window gets no <c>opener</c> (<c>noopener</c>, <c>noreferrer</c> or a <c>_blank</c> link).</summary>
    public bool NoOpener { get; init; }

    /// <summary>The request of the new window carries no referrer.</summary>
    public bool NoReferrer { get; init; }

    /// <summary><c>window.open</c>'s features ask for a popup window rather than a tab.</summary>
    public bool Popup { get; init; }

    /// <summary>The content width in CSS pixels that <c>window.open</c>'s features ask for, or null. A host may ignore it, like the three below.</summary>
    public int? Width { get; init; }

    /// <summary>The content height asked for, or null.</summary>
    public int? Height { get; init; }

    /// <summary>The left screen position asked for, or null.</summary>
    public int? Left { get; init; }

    /// <summary>The top screen position asked for, or null.</summary>
    public int? Top { get; init; }

    /// <summary>The page had transient user activation, which this request used up.</summary>
    public bool UserActivation { get; init; }
}

/// <summary>
/// The host's side of new windows (<see cref="WebHost.Windows"/>). The host makes and shows the window; the engine navigates it, gives it its
/// name and opener, and tells the host through <see cref="Navigable.Closed"/> when it goes away.
/// </summary>
/// <remarks>Called on the event-loop thread, from inside the task that asked.</remarks>
public interface IWindowHost
{
    /// <summary>
    /// True to open windows that no user gesture asked for. By default a page needs transient user activation, and each new window uses it up.
    /// </summary>
    bool AllowsPopups => false;

    /// <summary>The most windows that one first window and those opened from it can have open at once; further requests are blocked.</summary>
    int MaxOpenWindows => 20;

    /// <summary>
    /// Makes a window: a new <see cref="Navigable.Create(WebHost)"/> with whatever the host keeps per tab attached to it, on the same event-loop
    /// thread as <see cref="WindowOpenRequest.Source"/>. Subscribe to <see cref="Navigable.DocumentCreated"/> before returning: the engine
    /// replaces the initial document with one that has the right origin. Return null to block the window.
    /// </summary>
    /// <param name="request">What the page asked for.</param>
    Navigable? Open(WindowOpenRequest request);
}
