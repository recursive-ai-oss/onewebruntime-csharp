using System;
using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// Which optional spec groups a published (trimmed or NativeAOT) app keeps. Each property reads true unless the app's project names the group in
/// <c>&lt;OneWebRuntimeExcludeGroups&gt;</c> (for example <c>Svg;IndexedDb;Crypto</c>): the build then writes a feature switch the trimmer treats as a
/// constant, the group's bindings are no longer referenced by the window and worker realms, and they and the types only they reach are removed.
/// A script that uses an excluded group's globals sees them undefined, as in a browser without the feature. The core groups (DOM, events,
/// HTML, timing, CSSOM and the rest that the document model itself uses) cannot be excluded.
/// </summary>
internal static class WebFeatures
{
    private const string Prefix = "RecursiveAI.OneWebRuntime.Group.";

    [FeatureSwitchDefinition(Prefix + "Svg")]
    internal static bool Svg => Enabled(Prefix + "Svg");

    [FeatureSwitchDefinition(Prefix + "IndexedDb")]
    internal static bool IndexedDb => Enabled(Prefix + "IndexedDb");

    [FeatureSwitchDefinition(Prefix + "Crypto")]
    internal static bool Crypto => Enabled(Prefix + "Crypto");

    [FeatureSwitchDefinition(Prefix + "Animations")]
    internal static bool Animations => Enabled(Prefix + "Animations");

    [FeatureSwitchDefinition(Prefix + "Clipboard")]
    internal static bool Clipboard => Enabled(Prefix + "Clipboard");

    private static bool Enabled(string name) => !AppContext.TryGetSwitch(name, out bool enabled) || enabled;
}
