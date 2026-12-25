using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Storage;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>Navigator</c> (HTML §8.9.1): the identification, language, connectivity and concurrency values come from the host's
/// <see cref="NavigatorInfo"/>; <c>storage</c> is Storage Standard §7. <c>plugins</c> and <c>mimeTypes</c> are empty.
/// </summary>
public partial class Navigator
{
    private readonly ScriptingContext? _context;
    private IReadOnlyList<string>? _languages;

    internal Navigator(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    private ScriptingContext Context => _context ?? throw new InvalidOperationException("This Navigator has no document.");

    private NavigatorInfo Info => Context.Host.Navigator;

    private Clipboard.Clipboard? _clipboard;
    private UserActivation? _userActivation;

    /// <summary><c>navigator.clipboard</c> (Clipboard API §7): the host's clipboard, behind the permission and user activation checks.</summary>
    public virtual partial Clipboard.Clipboard Clipboard => _clipboard ??= new Clipboard.Clipboard(Context);

    /// <summary><c>navigator.userActivation</c> (HTML §6.4.5): whether the user has interacted with the page lately or ever.</summary>
    public virtual partial UserActivation UserActivation => _userActivation ??= new UserActivation(Context.Dom!.Activation);

    /// <summary><c>navigator.storage</c>: persistence and quota of the origin's storage.</summary>
    public virtual partial StorageManager Storage => Context.DocumentStorage.Manager;

    /// <summary><c>navigator.appCodeName</c>: always <c>Mozilla</c> (HTML §8.9.1.2, a compatibility constant).</summary>
    public virtual partial string AppCodeName => "Mozilla";

    /// <summary><c>navigator.appName</c>: always <c>Netscape</c>.</summary>
    public virtual partial string AppName => "Netscape";

    /// <summary><c>navigator.appVersion</c>: from <see cref="NavigatorInfo.AppVersion"/>.</summary>
    public virtual partial string AppVersion => Info.EffectiveAppVersion;

    /// <summary><c>navigator.platform</c>: from <see cref="NavigatorInfo.Platform"/>.</summary>
    public virtual partial string Platform => Info.EffectivePlatform;

    /// <summary>Implements <c>maxTouchPoints</c> (Pointer Events §10), from <see cref="NavigatorInfo.MaxTouchPoints"/>.</summary>
    public virtual partial int MaxTouchPoints => Info.MaxTouchPoints;

    /// <summary><c>navigator.product</c>: always <c>Gecko</c>.</summary>
    public virtual partial string Product => "Gecko";

    /// <summary><c>navigator.productSub</c>: always <c>20030107</c>.</summary>
    public virtual partial string ProductSub => "20030107";

    /// <summary><c>navigator.userAgentData</c> (User-Agent Client Hints §4): from <see cref="NavigatorInfo.UserAgentData"/>.</summary>
    public virtual partial UaClientHints.NavigatorUAData UserAgentData => new(Context);

    /// <summary><c>navigator.userAgent</c>: from <see cref="NavigatorInfo.UserAgent"/>.</summary>
    public virtual partial string UserAgent => Info.UserAgent;

    /// <summary><c>navigator.vendor</c>: the empty string.</summary>
    public virtual partial string Vendor => "";

    /// <summary><c>navigator.vendorSub</c>: the empty string.</summary>
    public virtual partial string VendorSub => "";

    /// <summary><c>navigator.oscpu</c>: the empty string.</summary>
    public virtual partial string Oscpu => "";

    /// <summary><c>navigator.language</c>: from <see cref="NavigatorInfo.Language"/>.</summary>
    public virtual partial string Language => Info.Language;

    /// <summary><c>navigator.languages</c>: from <see cref="NavigatorInfo.Languages"/>; the same list on every read.</summary>
    public virtual partial IReadOnlyList<string> Languages =>
        _languages is { } known && known.SequenceEqual(Info.EffectiveLanguages) ? known : _languages = [.. Info.EffectiveLanguages];

    /// <summary><c>navigator.onLine</c>: see <see cref="ScriptingContext.SetOnLine"/>.</summary>
    public virtual partial bool OnLine => Context.OnLine;

    /// <summary><c>navigator.cookieEnabled</c>: true while the host's cookie jar is enabled (<see cref="global::RecursiveAI.OneWebRuntime.Cookies.CookieJar.Enabled"/>), or when <see cref="NavigatorInfo.CookieEnabled"/> says so.</summary>
    public virtual partial bool CookieEnabled => Info.CookieEnabled || Context.Host.Cookies.Enabled;

    /// <summary><c>navigator.pdfViewerEnabled</c>: from <see cref="NavigatorInfo.PdfViewerEnabled"/>.</summary>
    public virtual partial bool PdfViewerEnabled => Info.PdfViewerEnabled;

    /// <summary><c>navigator.hardwareConcurrency</c>: from <see cref="NavigatorInfo.HardwareConcurrency"/>.</summary>
    public virtual partial ulong HardwareConcurrency => (ulong)Math.Max(1, Info.HardwareConcurrency);

    /// <summary><c>navigator.webdriver</c> (WebDriver §10.2): from <see cref="NavigatorInfo.Webdriver"/>.</summary>
    public virtual partial bool Webdriver => Info.Webdriver;

    /// <summary><c>navigator.taintEnabled()</c>: always false.</summary>
    public virtual partial bool TaintEnabled() => false;

    /// <summary><c>navigator.javaEnabled()</c>: always false.</summary>
    public virtual partial bool JavaEnabled() => false;

    private PluginArray? _plugins;
    private MimeTypeArray? _mimeTypes;
    private Permissions.Permissions? _permissions;

    /// <summary><c>plugins</c> (HTML §8.9.1.5): empty.</summary>
    public virtual partial PluginArray Plugins => _plugins ??= PluginArray.Empty();

    /// <summary><c>mimeTypes</c> (HTML §8.9.1.5): empty.</summary>
    public virtual partial MimeTypeArray MimeTypes => _mimeTypes ??= MimeTypeArray.Empty();

    private CredentialManagement.CredentialsContainer? _credentials;

    /// <summary><c>credentials</c> (Credential Management §2.3).</summary>
    public virtual partial CredentialManagement.CredentialsContainer Credentials => _credentials ??= new CredentialManagement.CredentialsContainer(Context);

    /// <summary><c>permissions</c> (Permissions §6).</summary>
    public virtual partial Permissions.Permissions Permissions => _permissions ??= new Permissions.Permissions(Context);

    /// <summary>
    /// <c>sendBeacon(url, data)</c> (Beacon §3): a keepalive POST through the host resolver whose response nobody reads. False when the
    /// body is over the keepalive limit.
    /// </summary>
    /// <exception cref="ArgumentException">The URL does not parse or is not http(s).</exception>
    public virtual partial bool SendBeacon(string url, object? data)
    {
        ArgumentNullException.ThrowIfNull(url);
        Fetch.Request request;
        try
        {
            request = new Fetch.Request(url, new Fetch.RequestInit { Method = "POST", Body = data, Keepalive = true, Credentials = Fetch.RequestCredentials.Include });
        }
        catch (ArgumentException) when (data is not null && Uri.TryCreate(new Uri(Context.DocumentObject!.URL), url, out Uri? parsed) && parsed.Scheme is "http" or "https")
        {
            return false;
        }
        if (!request.Url.StartsWith("http:", StringComparison.Ordinal) && !request.Url.StartsWith("https:", StringComparison.Ordinal))
        {
            throw WebErrors.TypeError("Failed to execute 'sendBeacon' on 'Navigator': Beacons are only supported over HTTP(S).");
        }
        // Beacon §3.1: false, and nothing sent, when the body does not fit beside those under way.
        if (!WebContext.Current.FitsKeepalive(Fetch.FetchApi.KeepaliveLength(request.Data)))
        {
            return false;
        }

        request.Data.InitiatorType = "beacon";
        _ = Fetch.FetchApi.FetchAsync(request, null).ContinueWith(static t => _ = t.Exception, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.ExecuteSynchronously, System.Threading.Tasks.TaskScheduler.Default);
        return true;
    }
}
