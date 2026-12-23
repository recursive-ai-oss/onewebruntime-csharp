using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// What a host says about the device and the page, beyond the viewport. One object serves a page with its frames, and may be changed while
/// the page is open: change it on the page's thread, then call <see cref="Hosting.ScriptingContext.HostSettingsChanged"/> on each
/// document. Null members are answered from the layout.
/// </summary>
public sealed class PageSettings
{
    /// <summary><c>screen.width</c> and <c>screen.availWidth</c>. Default: the layout viewport's width.</summary>
    public int? ScreenWidth { get; set; }

    /// <summary><c>screen.height</c> and <c>screen.availHeight</c>. Default: the layout viewport's height.</summary>
    public int? ScreenHeight { get; set; }

    /// <summary><c>screen.orientation.type</c>. Default: by the screen's shape.</summary>
    public OrientationType? ScreenOrientation { get; set; }

    /// <summary><c>screen.orientation.angle</c>. Default 0.</summary>
    public ushort? ScreenAngle { get; set; }

    /// <summary><c>window.devicePixelRatio</c>, where it differs from the ratio the layout paints at. Default: the layout's.</summary>
    public double? DevicePixelRatio { get; set; }

    /// <summary>
    /// False to run none of a document's own scripts and event handler attributes and to show its <c>noscript</c> content; code the host
    /// evaluates still runs. Read when a document is made. Default true.
    /// </summary>
    public bool ScriptingEnabled { get; set; } = true;
}
