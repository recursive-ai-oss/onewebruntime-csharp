using System;
using System.Diagnostics.CodeAnalysis;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>
/// Feature switches of the adapter. A published app (NativeAOT or trimmed) that wires the adapter but never runs script can turn the script
/// environment off with <c>&lt;OneWebRuntimeScript&gt;false&lt;/OneWebRuntimeScript&gt;</c> in its project; the trimmer then sees these properties as
/// constants and drops the document, the engine, the realm and the bindings that only script reaches. Without the setting (the default, and
/// always in a debug run) everything is on and the properties read true.
/// </summary>
internal static class OneAppFeatures
{
    private const string ScriptSwitch = "RecursiveAI.OneWebRuntime.OneApp.Script";

    /// <summary>Whether the window can have a script environment. False only when the app's project turned it off at publish.</summary>
    [FeatureSwitchDefinition(ScriptSwitch)]
    internal static bool Script => !AppContext.TryGetSwitch(ScriptSwitch, out bool enabled) || enabled;

    internal static NotSupportedException ScriptOff() =>
        new("The script environment was turned off for this app (OneWebRuntimeScript is false), so a window cannot run script or use JavaScript elements.");
}
