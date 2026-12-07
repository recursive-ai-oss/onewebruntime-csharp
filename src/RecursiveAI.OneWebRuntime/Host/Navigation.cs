using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>What a script asked the host to navigate to when the request cannot stay inside the document (HTML §7.4.2 "navigate").</summary>
public enum NavigationKind
{
    /// <summary>Load the URL as a new session history entry (<c>location.assign</c>, setting <c>location.href</c>).</summary>
    Push,

    /// <summary>Load the URL in place of the current entry (<c>location.replace</c>, or a navigation to the document's own URL).</summary>
    Replace,

    /// <summary>Load the current document's URL again (<c>location.reload()</c>, <c>history.go(0)</c>).</summary>
    Reload,
}

/// <summary>A navigation that leaves the current document. The document keeps running until the host decides what to do.</summary>
/// <param name="Url">The absolute destination URL, already parsed against the document's URL.</param>
/// <param name="Kind">How it enters the session history.</param>
public sealed record NavigationRequest(Uri Url, NavigationKind Kind);

/// <summary>
/// The host's answer to navigations a single document cannot perform itself: <c>location.assign</c> to another document, reload, and
/// <c>history.back()</c> past this document's own entries. The document performs fragment changes, <c>pushState</c> and
/// <c>replaceState</c> and traversals within its own entries without asking.
/// </summary>
/// <remarks>Called on the event-loop thread, from inside the task that ran the script. An implementation must not block; it
/// typically records the request and acts on it after the task. The default (<see cref="IgnoreNavigation"/>) does nothing.</remarks>
public interface INavigationHost
{
    /// <summary>A script asked to load another document or to reload this one.</summary>
    /// <param name="request">The request.</param>
    void Navigate(NavigationRequest request);

    /// <summary>A script asked to move through the session history by <paramref name="delta"/> entries and the target is not one of this document's entries.</summary>
    /// <param name="delta">Entries still to move: negative is back, positive is forward.</param>
    void Traverse(int delta);
}

/// <summary>The default <see cref="INavigationHost"/>: cross-document navigation does nothing.</summary>
public sealed class IgnoreNavigation : INavigationHost
{
    /// <summary>The shared instance.</summary>
    public static IgnoreNavigation Instance { get; } = new();

    /// <inheritdoc />
    public void Navigate(NavigationRequest request)
    {
    }

    /// <inheritdoc />
    public void Traverse(int delta)
    {
    }
}

/// <summary>An <see cref="INavigationHost"/> that records what it was asked, for tests.</summary>
public sealed class RecordingNavigation : INavigationHost
{
    /// <summary>The navigations requested, in order.</summary>
    public List<NavigationRequest> Requests { get; } = [];

    /// <summary>The traversal deltas requested, in order.</summary>
    public List<int> Traversals { get; } = [];

    /// <inheritdoc />
    public void Navigate(NavigationRequest request) => Requests.Add(request);

    /// <inheritdoc />
    public void Traverse(int delta) => Traversals.Add(delta);
}

/// <summary>
/// The values <c>navigator</c> reports (HTML §8.9.1 and the NavigatorID, NavigatorLanguage, NavigatorOnLine, NavigatorCookies and
/// NavigatorConcurrentHardware mixins), chosen by the host. Every member has a documented default; <c>init</c> a new value to change it.
/// </summary>
public sealed class NavigatorInfo
{
    /// <summary><c>navigator.userAgent</c>. Default: a Mozilla-compatible token naming this engine.</summary>
    public string UserAgent { get; init; } = "Mozilla/5.0 (compatible; OneWebRuntime)";

    /// <summary><c>navigator.appVersion</c>. Default: the user agent without its leading <c>Mozilla/</c>.</summary>
    public string? AppVersion { get; init; }

    /// <summary><c>navigator.platform</c>. Default: <c>Win32</c>, <c>MacIntel</c> or <c>Linux x86_64</c> by the operating system the process runs on.</summary>
    public string? Platform { get; init; }

    /// <summary><c>navigator.language</c>. Default <c>en-US</c>.</summary>
    public string Language { get; init; } = "en-US";

    /// <summary><c>navigator.languages</c>. Default: just <see cref="Language"/>.</summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary><c>navigator.onLine</c> at start. Default true. Change it at run time with <see cref="Hosting.ScriptingContext.SetOnLine"/>.</summary>
    public bool OnLine { get; init; } = true;

    /// <summary><c>navigator.hardwareConcurrency</c>. Default: the process's processor count; at least 1.</summary>
    public int HardwareConcurrency { get; init; } = Math.Max(1, Environment.ProcessorCount);

    /// <summary><c>navigator.cookieEnabled</c>. Default false; <c>navigator.cookieEnabled</c> is also true whenever the host's cookie jar is enabled, which it is by default, so a host only sets this to report cookies on without a jar.</summary>
    public bool CookieEnabled { get; init; }

    /// <summary><c>navigator.webdriver</c> (WebDriver §10.2). Default false.</summary>
    public bool Webdriver { get; init; }

    /// <summary><c>navigator.pdfViewerEnabled</c>. Default false.</summary>
    public bool PdfViewerEnabled { get; init; }

    internal string EffectivePlatform => Platform ?? (OperatingSystem.IsWindows() ? "Win32" : OperatingSystem.IsMacOS() ? "MacIntel" : "Linux x86_64");

    internal string EffectiveAppVersion => AppVersion ?? (UserAgent.StartsWith("Mozilla/", StringComparison.Ordinal) ? UserAgent[8..] : UserAgent);

    internal IReadOnlyList<string> EffectiveLanguages => Languages ?? [Language];
}
