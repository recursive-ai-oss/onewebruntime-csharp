using System.Threading;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Navigation;

public sealed partial class Navigable
{
    // Of the top-level navigable. Exits the host asked for and exits the event loop has carried out differ while one is on its way.
    private volatile bool _fullscreenShown;
    private int _fullscreenExitsAsked;
    private int _fullscreenExitsDone;

    /// <summary>
    /// True while this window (the top-level one of a frame) is shown full screen: from the host's <see cref="Host.IFullscreenHost.Enter"/>
    /// returning true until the page leaves or <see cref="ExitFullscreen"/> is called. Any thread may read it.
    /// </summary>
    public bool IsFullscreen => Top._fullscreenShown;

    internal int FullscreenExitsAsked => Volatile.Read(ref Top._fullscreenExitsAsked);

    // Nothing enters while the person's exit has yet to reach the documents.
    internal bool FullscreenExitPending => FullscreenExitsAsked != Volatile.Read(ref Top._fullscreenExitsDone);

    internal bool FullscreenShown
    {
        get => Top._fullscreenShown;
        set => Top._fullscreenShown = value;
    }

    internal void FullscreenExitsCarriedOut(int asked) => Volatile.Write(ref Top._fullscreenExitsDone, asked);

    /// <summary>
    /// The host takes the screen back, as for the Escape key. It may be called from any thread and waits for nothing of the page's:
    /// <see cref="IsFullscreen"/> is false when it returns, even while a script is stuck. The documents are told on the event loop
    /// (<c>fullscreenchange</c>). A request not yet answered is refused, and what the person did before is spent, so the page needs a new click or key press to ask again.
    /// </summary>
    public void ExitFullscreen()
    {
        Navigable top = Top;
        ScriptingContext context = top._active;
        Interlocked.Increment(ref top._fullscreenExitsAsked);
        top._fullscreenShown = false;
        context.Loop.QueueTask(TaskSource.UserInteraction, () => Html.Fullscreen.TakenByHost(top));
    }
}
