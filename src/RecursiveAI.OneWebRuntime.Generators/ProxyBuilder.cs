using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Generators.Manifest;
using RecursiveAI.OneWebRuntime.Generators.Mapping;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators;

/// <summary>One package to generate proxies for.</summary>
internal sealed class PackageRequest
{
    public string Package = "";
    public string Namespace = "";
    public List<string> Entries = new List<string>();
    public string Facade = "";
    /// <summary>Path of the package's package.json inside the file provider; module resolution starts there.</summary>
    public string PackageJsonPath = "";
    /// <summary>Text of the package's custom-elements.json, when it has one.</summary>
    public string? ManifestText;
}

/// <summary>Runs the whole pipeline for one package: parse and bind declarations, read the manifest, map, and write C#.</summary>
internal static class ProxyBuilder
{
    public static MappingResult Build(IFileProvider files, PackageRequest request, out string source, out CustomElementsManifest? manifest, HashSet<string>? elementMembers = null, SharedTypeNames? shared = null)
    {
        manifest = null;
        string? manifestError = null;
        if (request.ManifestText != null) manifest = CustomElementsManifest.Read(request.ManifestText, out manifestError);
        var program = new DeclarationProgram(files);
        var options = new MapperOptions
        {
            Package = request.Package,
            Namespace = request.Namespace,
            Entries = request.Entries,
            AnchorFile = request.PackageJsonPath,
            FacadeName = request.Facade,
            Manifest = manifest,
            ElementMembers = elementMembers,
            Shared = shared,
        };
        var result = new ProxyMapper(program, options).Map();
        if (manifestError != null)
            result.Diagnostics.Add(new MapDiagnostic { Id = "OWR006", Message = "custom-elements.json of " + request.Package + " could not be read: " + manifestError, Warning = true });
        // Packages that generate into one namespace (the app's own module next to the library it builds on) share the types they have in
        // common: the first to write a type owns it, so a value of it passes between the packages' members.
        if (shared != null)
            foreach (var t in result.Types)
                if (t.Kind != CsKind.Facade && !shared.Written.Add(request.Namespace + "." + t.Name)) t.Skip = true;
        source = CSharpWriter.Write(result, request.Package);
        return result;
    }
}
