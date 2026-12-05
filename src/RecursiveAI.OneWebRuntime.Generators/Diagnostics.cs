using Microsoft.CodeAnalysis;

namespace RecursiveAI.OneWebRuntime.Generators;

/// <summary>The diagnostics the proxy generator reports. Ids are stable; docs/proxies.md describes each.</summary>
internal static class Diagnostics
{
    private const string Category = "OneWebRuntime.Proxies";

    public static readonly DiagnosticDescriptor SyntaxNotUnderstood = new DiagnosticDescriptor("OWR001", "Declaration syntax not understood", "{0}", Category, DiagnosticSeverity.Warning, true);
    public static readonly DiagnosticDescriptor ModuleUnresolved = new DiagnosticDescriptor("OWR002", "Module not resolved", "{0}", Category, DiagnosticSeverity.Info, true);
    public static readonly DiagnosticDescriptor MappedToJsValue = new DiagnosticDescriptor("OWR003", "Type mapped to JsValue", "{0}", Category, DiagnosticSeverity.Info, true);
    public static readonly DiagnosticDescriptor Skipped = new DiagnosticDescriptor("OWR004", "Declaration skipped", "{0}", Category, DiagnosticSeverity.Info, true);
    public static readonly DiagnosticDescriptor NameCollision = new DiagnosticDescriptor("OWR005", "Name collision resolved", "{0}", Category, DiagnosticSeverity.Warning, true);
    public static readonly DiagnosticDescriptor ManifestUnreadable = new DiagnosticDescriptor("OWR006", "Custom elements manifest unreadable", "{0}", Category, DiagnosticSeverity.Warning, true);
    public static readonly DiagnosticDescriptor EntryMissing = new DiagnosticDescriptor("OWR007", "Entry point has no declarations", "{0}", Category, DiagnosticSeverity.Warning, true);
    public static readonly DiagnosticDescriptor ElementFromManifest = new DiagnosticDescriptor("OWR008", "Element built from the manifest alone", "{0}", Category, DiagnosticSeverity.Info, true);
    public static readonly DiagnosticDescriptor InputInvalid = new DiagnosticDescriptor("OWR009", "Proxy input invalid", "{0}", Category, DiagnosticSeverity.Warning, true);
    public static readonly DiagnosticDescriptor Summary = new DiagnosticDescriptor("OWR010", "Proxy generation summary", "{0}", Category, DiagnosticSeverity.Info, true);

    public static DiagnosticDescriptor ForId(string id)
    {
        switch (id)
        {
            case "OWR001": return SyntaxNotUnderstood;
            case "OWR002": return ModuleUnresolved;
            case "OWR003": return MappedToJsValue;
            case "OWR004": return Skipped;
            case "OWR005": return NameCollision;
            case "OWR006": return ManifestUnreadable;
            case "OWR007": return EntryMissing;
            case "OWR008": return ElementFromManifest;
            case "OWR009": return InputInvalid;
            default: return Summary;
        }
    }
}
