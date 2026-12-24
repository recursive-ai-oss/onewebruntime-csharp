using System;
using OneRender.Layout;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Headless;

/// <summary>How a <see cref="HeadlessPage"/> is made. Everything has a deterministic default except <see cref="Resolver"/>.</summary>
public sealed class HeadlessOptions
{
    /// <summary>What <c>navigator</c> reports.</summary>
    public RecursiveAI.OneWebRuntime.Host.NavigatorInfo? Navigator { get; init; }

    /// <summary>The screen, the pixel ratio and whether the page's scripts run.</summary>
    public RecursiveAI.OneWebRuntime.Host.PageSettings? Settings { get; init; }

    /// <summary>Where <c>navigator.geolocation</c> answers from.</summary>
    public RecursiveAI.OneWebRuntime.Host.GeolocationSource? Geolocation { get; init; }

    /// <summary>The page's cookie store. Default none: a new, empty one for the page.</summary>
    public RecursiveAI.OneWebRuntime.Cookies.CookieJar? Cookies { get; init; }

    /// <summary>Answers <c>alert</c>, <c>confirm</c> and <c>prompt</c>; null (the default) dismisses them.</summary>
    public RecursiveAI.OneWebRuntime.Host.IScriptDialogHandler? Dialogs { get; init; }

    /// <summary>The system clipboard behind <c>navigator.clipboard</c> and the clipboard events. Default none.</summary>
    public RecursiveAI.OneWebRuntime.Host.IClipboardHost? Clipboard { get; init; }

    /// <summary>How permissions such as <c>clipboard-read</c> are asked. Default: every request is denied.</summary>
    public RecursiveAI.OneWebRuntime.Host.IPermissionPrompt? Permissions { get; init; }

    /// <summary>
    /// The host's say over the page's navigations and its prompt for a cancelled <c>beforeunload</c> (see <see cref="RecursiveAI.OneWebRuntime.Host.INavigationPolicy"/>).
    /// Default none: every navigation proceeds and the page is left without a prompt.
    /// </summary>
    public RecursiveAI.OneWebRuntime.Host.INavigationPolicy? NavigationPolicy { get; init; }

    /// <summary>
    /// Makes the windows that links, forms and <c>window.open</c> ask for; without it none opens. A window it makes is a
    /// <see cref="RecursiveAI.OneWebRuntime.Navigation.Navigable"/>, not another <see cref="HeadlessPage"/>.
    /// </summary>
    public RecursiveAI.OneWebRuntime.Host.IWindowHost? Windows { get; init; }

    /// <summary>Where every request goes: the document itself, scripts, style sheets, <c>fetch()</c>. Required. Nothing else reaches the network or the disk.</summary>
    public required IResourceResolver Resolver { get; init; }

    /// <summary>The clock and scheduler. Time moves only when the page runs (<see cref="HeadlessPage.RunUntilIdle"/>, <see cref="HeadlessPage.AdvanceTime"/>). Default: a new clock at 2000-01-01T00:00:00Z, monotonic zero.</summary>
    public ManualClock? Clock { get; init; }

    /// <summary>Viewport width in CSS pixels. Default 800.</summary>
    public int Width { get; init; } = 800;

    /// <summary>Viewport height in CSS pixels. Default 600.</summary>
    public int Height { get; init; } = 600;

    /// <summary>Device pixels per CSS pixel. Default 1.</summary>
    public double DevicePixelRatio { get; init; } = 1;

    /// <summary>Where the page's console output goes. Default: a <see cref="RecordingConsole"/> reachable as <see cref="HeadlessPage.Console"/>.</summary>
    public IConsoleSink? Console { get; init; }

    /// <summary>
    /// The display and user preferences media queries see (pointer, hover, color scheme and the like); <see cref="Width"/>,
    /// <see cref="Height"/> and <see cref="DevicePixelRatio"/> override its viewport values. Default: a light screen with a fine,
    /// hovering pointer.
    /// </summary>
    public RecursiveAI.OneHtml.Css.MediaFeatures? Media { get; init; }

    /// <summary>The scrollbars of the viewport and of scroll containers: <c>Classic</c> takes layout space, <c>Hidden</c> none (as a browser run headless draws them). Default <c>Classic</c>.</summary>
    public OneRender.Layout.ScrollbarMode Scrollbars { get; init; } = OneRender.Layout.ScrollbarMode.Classic;

    /// <summary>Fonts for text layout. Default: onerender's default provider.</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>The rasterizer behind <c>canvas</c>; default: OneImage with the page's fonts. Canvas bitmaps are composited into <see cref="HeadlessPage.Capture"/>.</summary>
    public RecursiveAI.OneWebRuntime.Host.ICanvasHost? Canvas { get; init; }

    /// <summary>
    /// The most steps one run may take before it stops with <see cref="StopReason.StepBudget"/>: a step is one event-loop task, one timer
    /// advance or one frame. Default 200000.
    /// </summary>
    public long StepBudget { get; init; } = 200_000;

    /// <summary>
    /// How long, in real milliseconds, a request waits for the resolver before it fails as a network error. A guard against a resolver
    /// that never answers, not a time source: the page's clock does not move while it waits. Default 30000.
    /// </summary>
    public int ResolverWaitMilliseconds { get; init; } = 30_000;

    /// <summary>
    /// The longest, in real time, that one task with its microtask checkpoint may run before script is stopped and
    /// the run returns <see cref="StopReason.ScriptTimeout"/>. The page's clock does not move while script runs, so this is wall time. Use
    /// <see cref="TimeSpan.Zero"/> to turn the watchdog off. Default 15 seconds.
    /// </summary>
    public TimeSpan ScriptTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Scripts run before any script of every document the page shows (they are the first entries of <c>Navigable.InitScripts</c>), each on the page's event loop, in order, as classic scripts. Default none.</summary>
    public System.Collections.Generic.IReadOnlyList<string> InitScripts { get; init; } = [];

    /// <summary>The refresh interval, in virtual milliseconds, between rendering opportunities. Default 1000/60.</summary>
    public double FrameIntervalMilliseconds { get; init; } = 1000.0 / 60;

    /// <summary>
    /// Called once on the page's event-loop thread after the page exists and before any script of the document (and before
    /// <see cref="InitScripts"/>) runs: the place to attach C# listeners, define host objects or set up a test driver. Default none.
    /// </summary>
    public Action<HeadlessPage>? BeforeScripts { get => _beforeScripts; init => _beforeScripts = value; }

    /// <summary>
    /// Whether <c>img</c> elements load: they fetch through <see cref="Resolver"/>, decode, fire <c>load</c> or <c>error</c> and delay the document's
    /// load event. Default true. False keeps images unloaded for script (they still paint when the resolver serves them).
    /// </summary>
    public bool LoadImages { get; init; } = true;

    /// <summary>The media player behind <c>video</c>, <c>audio</c> and Media Source Extensions (<see cref="WebHost.Playback"/>). Default: none, so no format can be played.</summary>
    public IMediaPlayback? Playback { get; init; }

    /// <summary>The screen for the Fullscreen API. Default: every request the standard allows is granted.</summary>
    public RecursiveAI.OneWebRuntime.Host.IFullscreenHost? Fullscreen { get; init; }

    /// <summary>What <c>window.print()</c> does (<see cref="WebHost.Print"/>). Default: nothing.</summary>
    public Action<RecursiveAI.OneWebRuntime.Hosting.ScriptingContext>? Print { get; init; }

    private Action<HeadlessPage>? _beforeScripts;

    // A copy with another BeforeScripts: every other setting is the caller's.
    internal HeadlessOptions WithBeforeScripts(Action<HeadlessPage> beforeScripts)
    {
        var copy = (HeadlessOptions)MemberwiseClone();
        copy._beforeScripts = beforeScripts;
        return copy;
    }
}

// A headless page has no screen to protect.
internal sealed class GrantsFullscreen : RecursiveAI.OneWebRuntime.Host.IFullscreenHost
{
    internal static GrantsFullscreen Instance { get; } = new();

    public bool Enter(RecursiveAI.OneWebRuntime.Host.FullscreenRequest request) => true;

    public void Exit(RecursiveAI.OneWebRuntime.Navigation.Navigable window)
    {
    }
}
