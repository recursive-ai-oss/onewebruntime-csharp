using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.PlatformTests;

/// <summary>Every shared test, listed explicitly so no reflection is needed to find them.</summary>
public static class PlatformSuite
{
    /// <summary>The shared tests of every area.</summary>
    public static IReadOnlyList<PlatformTest> All { get; } = [.. DomTests.All, .. EventTests.All, .. StyleTests.All];
}
