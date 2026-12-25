using System;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Navigation;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>A document asks for the screen for one of its elements.</summary>
/// <param name="Window">The top-level window to show full screen.</param>
/// <param name="Element">The element that asked.</param>
/// <param name="Origin">The origin of the document that asked, to tell the person; <c>null</c> (the text) for an opaque origin.</param>
/// <param name="NavigationUI">Whether the page would like the host's navigation controls kept.</param>
public sealed record FullscreenRequest(Navigable Window, Dom.Element Element, string Origin, FullscreenNavigationUI NavigationUI);

/// <summary>
/// The host's screen (Fullscreen API). The engine checks what the standard asks (user activation, the permissions policy) before it asks the
/// host; the host then gives the window the whole screen, or refuses. Both members are called on the event-loop thread.
/// </summary>
/// <remarks>
/// The host takes the screen back with <see cref="Navigable.ExitFullscreen"/>, from any thread and whatever the page is doing, and must do so
/// for the person's close request (Escape): the engine does not read that key. A host should also tell the person which origin took the screen.
/// </remarks>
public interface IFullscreenHost
{
    /// <summary>A document takes the screen. Called again when another element of a window already shown full screen takes it.</summary>
    /// <remarks>
    /// Give the page its larger viewport after this returns, not inside it, and the windowed one back inside <see cref="Exit"/> or before calling
    /// <see cref="Navigable.ExitFullscreen"/>: the element's state is then set and cleared in the windowed viewport, and the scroll position comes back.
    /// </remarks>
    /// <param name="request">What asked.</param>
    /// <returns>False to refuse: the page's promise is rejected and <c>fullscreenerror</c> fires.</returns>
    bool Enter(FullscreenRequest request);

    /// <summary>The page left full screen by itself (script, the element removed, a navigation). Not called after <see cref="Navigable.ExitFullscreen"/>.</summary>
    /// <param name="window">The top-level window.</param>
    void Exit(Navigable window);
}
