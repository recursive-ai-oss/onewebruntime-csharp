using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.UaClientHints;

/// <summary>
/// <c>NavigatorUAData</c> (User-Agent Client Hints §4), over the host's <see cref="NavigatorInfo.UserAgentData"/>. A host that gives none
/// offers neither the interface nor <c>navigator.userAgentData</c>, and the attribute is in secure contexts only.
/// </summary>
public partial class NavigatorUAData
{
    private static readonly UserAgentMetadata Empty = new();

    private readonly ScriptingContext? _context;
    private IReadOnlyList<NavigatorUABrandVersion>? _brands;

    internal NavigatorUAData(ScriptingContext context)
        : this() => _context = context;

    private ScriptingContext Context => _context!;

    private UserAgentMetadata Data => Context.Host.Navigator.UserAgentData ?? Empty;

    internal static bool IsOffered(WebRealm realm) => realm.Host.Navigator.UserAgentData is not null;

    internal static bool IsExposed(WebRealm realm) => IsOffered(realm) && realm.Owner is not ScriptingContext { IsSecureEnvironment: false };

    /// <summary><c>brands</c>.</summary>
    public virtual partial IReadOnlyList<NavigatorUABrandVersion> Brands => _brands ??= List(Data.Brands);

    /// <summary><c>mobile</c>.</summary>
    public virtual partial bool Mobile => Data.Mobile;

    /// <summary><c>platform</c>.</summary>
    public virtual partial string Platform => Data.Platform;

    /// <summary>
    /// <c>getHighEntropyValues()</c>: the low entropy values and those of <paramref name="hints"/>; only the former in a document whose
    /// Permissions Policy refuses <c>ch-ua-high-entropy-values</c>.
    /// </summary>
    public virtual partial Task<UADataValues> GetHighEntropyValues(IReadOnlyList<string> hints)
    {
        UserAgentMetadata data = Data;
        bool allowed = Context.FeaturePolicy.IsEnabled("ch-ua-high-entropy-values", enabledEverywhere: true);
        bool Asked(string hint) => allowed && hints.Contains(hint);
        return Task.FromResult(new UADataValues
        {
            Brands = List(data.Brands),
            Mobile = data.Mobile,
            Platform = data.Platform,
            Architecture = Asked("architecture") ? data.Architecture : null,
            Bitness = Asked("bitness") ? data.Bitness : null,
            FormFactors = Asked("formFactors") ? [.. data.FormFactors] : null,
            FullVersionList = Asked("fullVersionList") ? List(data.FullVersionList) : null,
            Model = Asked("model") ? data.Model : null,
            PlatformVersion = Asked("platformVersion") ? data.PlatformVersion : null,
            UaFullVersion = Asked("uaFullVersion") ? data.FullVersion : null,
            Wow64 = Asked("wow64") ? data.Wow64 : null,
        });
    }

    /// <summary><c>toJSON()</c>: the low entropy values.</summary>
    public virtual partial UALowEntropyJSON ToJSON() => new() { Brands = List(Data.Brands), Mobile = Data.Mobile, Platform = Data.Platform };

    private static IReadOnlyList<NavigatorUABrandVersion> List(IReadOnlyList<UserAgentBrand> brands) =>
        [.. brands.Select(b => new NavigatorUABrandVersion { Brand = b.Brand, Version = b.Version })];
}
