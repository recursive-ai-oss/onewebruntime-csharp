using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Builds small npm trees in memory: <c>/w/node_modules/&lt;package&gt;/...</c>.</summary>
internal sealed class TestPackage
{
    public const string Root = "/w/node_modules/";
    private readonly Dictionary<string, string> _files = new Dictionary<string, string>();

    public TestPackage Add(string path, string text)
    {
        _files[path.StartsWith('/') ? path : Root + path] = text;
        return this;
    }

    /// <summary>A package with a package.json (types: index.d.ts) and an index.d.ts.</summary>
    public TestPackage Package(string name, string indexDts, string? manifest = null)
    {
        Add(name + "/package.json", "{\"name\":\"" + name + "\",\"version\":\"1.0.0\",\"types\":\"index.d.ts\"}");
        Add(name + "/index.d.ts", indexDts);
        if (manifest != null) Add(name + "/custom-elements.json", manifest);
        return this;
    }

    public DictionaryFileProvider Files => new DictionaryFileProvider(new Dictionary<string, string>(_files));

    public PackageRequest Request(string name, params string[] entries)
    {
        var r = new PackageRequest { Package = name, Namespace = "T." + RecursiveAI.OneWebRuntime.Generators.Mapping.Names.Pascal(name), PackageJsonPath = Root + name + "/package.json" };
        r.Entries.AddRange(entries.Length > 0 ? entries : new[] { name });
        if (_files.TryGetValue(Root + name + "/custom-elements.json", out string? m)) r.ManifestText = m;
        return r;
    }

    /// <summary>Maps the package and returns the generated source and result.</summary>
    public RecursiveAI.OneWebRuntime.Generators.Mapping.MappingResult Generate(string name, out string source, params string[] entries) =>
        ProxyBuilder.Build(Files, Request(name, entries), out source, out _);
}
