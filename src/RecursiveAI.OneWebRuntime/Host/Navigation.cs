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

    /// <summary>
    /// Move through the session history to an entry that belongs to another document (<c>history.back()</c> and the like). Only an
    /// <see cref="INavigationPolicy"/> sees this kind; <see cref="NavigationRequest.Url"/> is the URL of the entry the traversal goes to.
    /// </summary>
    Traverse,
}

/// <summary>A navigation that leaves the current document. The document keeps running until the host decides what to do.</summary>
/// <param name="Url">The absolute destination URL, already parsed against the document's URL.</param>
/// <param name="Kind">How it enters the session history.</param>
public sealed record NavigationRequest(Uri Url, NavigationKind Kind)
{
    /// <summary>The request method. Default <c>GET</c>.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The request body.</summary>
    public ReadOnlyMemory<byte> Body { get; init; }

    /// <summary>The <c>Content-Type</c> of <see cref="Body"/>.</summary>
    public string? ContentType { get; init; }

    /// <summary>
    /// The address of the document the navigation comes from, or null for none. A navigable sends it as <c>Referer</c> cut down by the
    /// <c>strict-origin-when-cross-origin</c> policy.
    /// </summary>
    public Uri? Referrer { get; init; }

    /// <summary>Set by a link with a <c>download</c> attribute: the file name it suggests (possibly empty). The response is not shown.</summary>
    public string? Download { get; init; }

    /// <summary>The frame that navigates; null for the top level.</summary>
    public global::RecursiveAI.OneWebRuntime.Navigation.Navigable? Frame { get; init; }

    // What the navigate event says about the navigation, and the navigation API state of the entry it makes.
    internal global::RecursiveAI.OneWebRuntime.Dom.Element? SourceElement { get; init; }

    internal bool UserInitiated { get; init; }

    internal global::RecursiveAI.OneWebRuntime.Fetch.FormData? FormData { get; init; }

    internal global::RecursiveAI.OneWebRuntime.Html.SerializedValue? NavigationState { get; init; }

    // A form submission: the submitting document's policies, whose form-action governs where redirects may lead.
    internal global::RecursiveAI.OneWebRuntime.Csp.CspList? FormPolicy { get; init; }

    // The markup of an about:srcdoc document.
    internal string? SourceDocument { get; init; }

    // A form with rel=noreferrer: the request's Origin header is "null".
    internal bool NoReferrer { get; init; }

    // A frame loading what its element names, which no act of the user's starts; and window.open, which has used up the activation that started it.
    internal bool FromElement { get; init; }

    internal bool Activated { get; init; }

    // A link's referrerpolicy; null for the asking document's policy.
    internal string? ReferrerPolicy { get; init; }
}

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

/// <summary>What an <see cref="INavigationPolicy"/> decided about a navigation.</summary>
public enum NavigationDecision
{
    /// <summary>The engine performs the navigation.</summary>
    Proceed,

    /// <summary>Nothing happens: the document stays and the navigation ends as cancelled.</summary>
    Cancel,

    /// <summary>The host took the navigation over (opened the system browser, say): the document stays and the engine does nothing more.</summary>
    Handled,
}

/// <summary>
/// The host's say over the navigations a <see cref="Navigation.Navigable"/> performs. Set it as <see cref="WebHost.NavigationPolicy"/>; both
/// members have defaults, so an implementation overrides only what it needs. Without a policy every navigation proceeds and a document is left
/// without a prompt.
/// </summary>
/// <remarks>Called on the event-loop thread, from inside the task that started the navigation. An implementation must not block for long.</remarks>
public interface INavigationPolicy
{
    /// <summary>
    /// Called before the engine starts a navigation (a link, <c>location</c>, <c>history</c> across documents, <c>reload()</c>, or the C# API),
    /// before <c>beforeunload</c> fires. A host that opens links to another origin in the system browser answers <see cref="NavigationDecision.Handled"/> for them.
    /// </summary>
    /// <param name="request">The navigation: its absolute URL and how it enters the session history.</param>
    NavigationDecision Decide(NavigationRequest request) => NavigationDecision.Proceed;

    /// <summary>
    /// Called when a <c>beforeunload</c> listener asked to stay (HTML §7.4.? "prompt to unload a document": it cancelled the event). The host's
    /// own prompt: return true to leave anyway, false to stay. Without a policy the document is left, because the engine shows no prompt.
    /// </summary>
    /// <param name="request">The navigation that would unload the document.</param>
    bool ConfirmLeave(NavigationRequest request) => true;

    /// <summary>
    /// Offers a response that is not shown in a document: a type the engine does not display, <c>Content-Disposition: attachment</c> or a
    /// <c>download</c> link. Return true to take it: the host then reads <see cref="ResourceResponse.Body"/> at its own pace and disposes
    /// the response. The document stays either way.
    /// </summary>
    /// <param name="request">The navigation that got the response.</param>
    /// <param name="response">The response, its body unread.</param>
    bool TakeResponse(NavigationRequest request, ResourceResponse response) => false;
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
/// NavigatorConcurrentHardware mixins), chosen by the host. Every member has a documented default. A value changed
/// while a page is open is seen by its documents and workers; call <see cref="Hosting.ScriptingContext.HostSettingsChanged"/> for the events.
/// </summary>
public sealed class NavigatorInfo
{
    // Written only while the object holding it is initialised, so two objects may share one.
    private Values _values = new();

    /// <summary><c>navigator.userAgent</c>. Default: a Mozilla-compatible token naming this engine.</summary>
    public string UserAgent { get => _values.UserAgent; init => _values.UserAgent = value; }

    /// <summary><c>navigator.appVersion</c>. Default: the user agent without its leading <c>Mozilla/</c>.</summary>
    public string? AppVersion { get => _values.AppVersion; init => _values.AppVersion = value; }

    /// <summary><c>navigator.platform</c>. Default: <c>Win32</c>, <c>MacIntel</c> or <c>Linux x86_64</c> by the operating system the process runs on.</summary>
    public string? Platform { get => _values.Platform; init => _values.Platform = value; }

    /// <summary>What <c>navigator.userAgentData</c> reports. Default null: <c>navigator</c> has no such attribute. Whether it has one is fixed when a document is made.</summary>
    public UserAgentMetadata? UserAgentData { get => _values.UserAgentData; init => _values.UserAgentData = value; }

    /// <summary><c>navigator.language</c>. Default <c>en-US</c>.</summary>
    public string Language { get => _values.Language; init => _values.Language = value; }

    /// <summary><c>navigator.languages</c>. Default: just <see cref="Language"/>.</summary>
    public IReadOnlyList<string>? Languages { get => _values.Languages; init => _values.Languages = value; }

    /// <summary>The default locale of the script engine's <c>Intl</c>. Default: <see cref="Language"/>.</summary>
    public string? Locale { get => _values.Locale; init => _values.Locale = value; }

    /// <summary><c>navigator.maxTouchPoints</c>. Default 0, a device without a touch screen.</summary>
    public int MaxTouchPoints { get => _values.MaxTouchPoints; init => _values.MaxTouchPoints = value; }

    /// <summary><c>navigator.onLine</c> at start. Default true. Change it at run time with <see cref="Hosting.ScriptingContext.SetOnLine"/>.</summary>
    public bool OnLine { get => _values.OnLine; init => _values.OnLine = value; }

    /// <summary><c>navigator.hardwareConcurrency</c>. Default: the process's processor count; at least 1.</summary>
    public int HardwareConcurrency { get => _values.HardwareConcurrency; init => _values.HardwareConcurrency = value; }

    /// <summary><c>navigator.cookieEnabled</c>. Default false; <c>navigator.cookieEnabled</c> is also true whenever the host's cookie jar is enabled, which it is by default, so a host only sets this to report cookies on without a jar.</summary>
    public bool CookieEnabled { get => _values.CookieEnabled; init => _values.CookieEnabled = value; }

    /// <summary><c>navigator.webdriver</c> (WebDriver §10.2). Default false.</summary>
    public bool Webdriver { get => _values.Webdriver; init => _values.Webdriver = value; }

    /// <summary><c>navigator.pdfViewerEnabled</c>. Default false.</summary>
    public bool PdfViewerEnabled { get => _values.PdfViewerEnabled; init => _values.PdfViewerEnabled = value; }

    /// <summary><c>navigator.connection</c>. Default: the <see cref="NetworkConditions"/> defaults.</summary>
    public NetworkConditions Connection { get => _values.Connection; init => _values.Connection = value; }

    /// <summary><c>navigator.deviceMemory</c> in gigabytes (Device Memory), which pages get rounded down to 0.25, 0.5, 1, 2, 4 or 8. Default 8.</summary>
    public double DeviceMemory { get => _values.DeviceMemory; init => _values.DeviceMemory = value; }

    /// <summary><c>navigator.doNotTrack</c>: <c>"1"</c>, <c>"0"</c> or null. Default null, no preference.</summary>
    public string? DoNotTrack { get => _values.DoNotTrack; init => _values.DoNotTrack = value; }

    /// <summary><c>navigator.getBattery()</c>. Default: the <see cref="BatteryState"/> defaults.</summary>
    public BatteryState Battery { get => _values.Battery; init => _values.Battery = value; }

    /// <summary>
    /// Takes every value of <paramref name="values"/>, for the pages, frames and workers that hold this object. Call it on the page's thread, then
    /// <see cref="Hosting.ScriptingContext.HostSettingsChanged"/> on each document.
    /// </summary>
    /// <param name="values">The new values, all of them: one left at its default goes back to the default.</param>
    public void Update(NavigatorInfo values)
    {
        ArgumentNullException.ThrowIfNull(values);
        _values = values._values;
    }

    internal string EffectivePlatform => Platform ?? (OperatingSystem.IsWindows() ? "Win32" : OperatingSystem.IsMacOS() ? "MacIntel" : "Linux x86_64");

    internal string EffectiveAppVersion => AppVersion ?? (UserAgent.StartsWith("Mozilla/", StringComparison.Ordinal) ? UserAgent[8..] : UserAgent);

    internal IReadOnlyList<string> EffectiveLanguages => Languages ?? [Language];

    private sealed class Values
    {
        public string UserAgent = "Mozilla/5.0 (compatible; OneWebRuntime)";
        public string? AppVersion;
        public string? Platform;
        public UserAgentMetadata? UserAgentData;
        public string Language = "en-US";
        public IReadOnlyList<string>? Languages;
        public string? Locale;
        public int MaxTouchPoints;
        public bool OnLine = true;
        public int HardwareConcurrency = Math.Max(1, Environment.ProcessorCount);
        public bool CookieEnabled;
        public bool Webdriver;
        public NetworkConditions Connection = new();
        public double DeviceMemory = 8;
        public string? DoNotTrack;
        public BatteryState Battery = new();
        public bool PdfViewerEnabled;
    }
}
