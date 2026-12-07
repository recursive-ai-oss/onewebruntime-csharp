using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Storage;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>Navigator</c> (HTML §8.9.1): the identification, language, connectivity and concurrency values come from the host's
/// <see cref="NavigatorInfo"/>; <c>storage</c> is Storage Standard §7. <c>plugins</c>, <c>mimeTypes</c> and <c>userActivation</c> are not
/// implemented.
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

    /// <summary>Implements <c>maxTouchPoints</c> (Pointer Events §10): the host has no touch screen to report, so 0 (a desktop browser without one answers the same).</summary>
    public virtual partial int MaxTouchPoints => 0;

    /// <summary><c>navigator.product</c>: always <c>Gecko</c>.</summary>
    public virtual partial string Product => "Gecko";

    /// <summary><c>navigator.productSub</c>: always <c>20030107</c>.</summary>
    public virtual partial string ProductSub => "20030107";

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
    public virtual partial IReadOnlyList<string> Languages => _languages ??= [.. Info.EffectiveLanguages];

    /// <summary><c>navigator.onLine</c>: see <see cref="ScriptingContext.SetOnLine"/>.</summary>
    public virtual partial bool OnLine => Context.OnLine;

    /// <summary><c>navigator.cookieEnabled</c>: true while the host's cookie jar is enabled (<see cref="global::RecursiveAI.OneWebRuntime.Cookies.CookieJar.Enabled"/>), or when <see cref="NavigatorInfo.CookieEnabled"/> says so.</summary>
    public virtual partial bool CookieEnabled => Info.CookieEnabled || Context.Host.Cookies.Enabled;

    /// <summary><c>navigator.pdfViewerEnabled</c>: from <see cref="NavigatorInfo.PdfViewerEnabled"/>.</summary>
    public virtual partial bool PdfViewerEnabled => Info.PdfViewerEnabled;

    /// <summary><c>navigator.hardwareConcurrency</c>: from <see cref="NavigatorInfo.HardwareConcurrency"/>.</summary>
    public virtual partial ulong HardwareConcurrency => (ulong)Math.Max(1, Info.HardwareConcurrency);

    /// <summary><c>navigator.webdriver</c> (WebDriver §10.2): from <see cref="NavigatorInfo.Webdriver"/>. Hand-written; the WebDriver IDL is not in the generated groups.</summary>
    public virtual bool Webdriver => Info.Webdriver;

    /// <summary><c>navigator.taintEnabled()</c>: always false.</summary>
    public virtual partial bool TaintEnabled() => false;

    /// <summary><c>navigator.javaEnabled()</c>: always false.</summary>
    public virtual partial bool JavaEnabled() => false;
}
