using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>One entry of the brand list of User-Agent Client Hints.</summary>
/// <param name="Brand">The brand's name.</param>
/// <param name="Version">Its version: the major version in <see cref="UserAgentMetadata.Brands"/>, the whole one in <see cref="UserAgentMetadata.FullVersionList"/>.</param>
public sealed record UserAgentBrand(string Brand, string Version);

/// <summary>
/// What the user agent says of itself through User-Agent Client Hints: <c>navigator.userAgentData</c> reports it, and a host that sends the
/// <c>Sec-CH-UA</c> request headers builds them from the same object. Every member left out is empty.
/// </summary>
public sealed record UserAgentMetadata
{
    /// <summary><c>brands</c>: names with major versions.</summary>
    public IReadOnlyList<UserAgentBrand> Brands { get; init; } = [];

    /// <summary><c>fullVersionList</c>: the same names with whole versions.</summary>
    public IReadOnlyList<UserAgentBrand> FullVersionList { get; init; } = [];

    /// <summary><c>uaFullVersion</c>.</summary>
    public string FullVersion { get; init; } = "";

    /// <summary><c>platform</c>, such as <c>Linux</c> or <c>Android</c>.</summary>
    public string Platform { get; init; } = "";

    /// <summary><c>platformVersion</c>.</summary>
    public string PlatformVersion { get; init; } = "";

    /// <summary><c>architecture</c>, such as <c>x86</c> or <c>arm</c>.</summary>
    public string Architecture { get; init; } = "";

    /// <summary><c>bitness</c>.</summary>
    public string Bitness { get; init; } = "";

    /// <summary><c>model</c>: the device's model.</summary>
    public string Model { get; init; } = "";

    /// <summary><c>mobile</c>.</summary>
    public bool Mobile { get; init; }

    /// <summary><c>wow64</c>.</summary>
    public bool Wow64 { get; init; }

    /// <summary><c>formFactors</c>, such as <c>Desktop</c> or <c>Mobile</c>.</summary>
    public IReadOnlyList<string> FormFactors { get; init; } = [];
}
