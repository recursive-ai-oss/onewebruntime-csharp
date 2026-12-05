using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.IdlGen;
using Xunit;

namespace RecursiveAI.IdlGen.Tests;

public sealed class SnapshotTests
{
    private static readonly System.Lazy<IdlModel> s_model = new(() => IdlModel.LoadDirectory(Snapshot.Directory));

    private static IdlModel Model => s_model.Value;

    [Fact]
    public void Whole_snapshot_parses_and_merges_with_zero_diagnostics()
    {
        Assert.True(System.IO.Directory.GetFiles(Snapshot.Directory, "*.idl").Length > 300);
        Assert.Empty(Model.Diagnostics);
    }

    [Fact]
    public void Core_definitions_are_present()
    {
        foreach (var name in new[] { "Node", "Element", "Document", "HTMLElement", "EventTarget", "Window", "Event", "Response", "URL", "CustomElementRegistry" })
        {
            Assert.True(Model.Interfaces.ContainsKey(name), name);
        }
        Assert.True(Model.Enums.ContainsKey("DocumentReadyState"));
        Assert.True(Model.Dictionaries.ContainsKey("EventInit"));
        Assert.True(Model.Namespaces.ContainsKey("CSS"));
        Assert.True(Model.Callbacks.ContainsKey("EventListener") || Model.Interfaces["EventListener"].IsCallback);
    }

    [Fact]
    public void Partials_and_mixins_merge_across_files()
    {
        var element = Model.Interfaces["Element"];
        // Declared in dom.idl, extended by partials in cssom-view.idl, html.idl, and by mixins from other files.
        var own = element.Members.OfType<IdlOperation>().Select(o => (o.Name, o.Source)).ToList();
        Assert.Contains(("getAttribute", "dom.idl"), own);
        Assert.Contains(own, o => o.Name == "getBoundingClientRect" && o.Source == "cssom-view.idl");
        var effective = Model.EffectiveMembers(element).OfType<IdlOperation>().Select(o => o.Name).ToList();
        Assert.Contains("querySelector", effective);   // ParentNode mixin
        Assert.Contains("remove", effective);          // ChildNode mixin
        Assert.Contains("ParentNode", Model.MixinsOf("Element"));
        var doc = Model.EffectiveMembers(Model.Interfaces["Document"]).OfType<IdlOperation>().Select(o => o.Name).ToList();
        Assert.Contains("elementFromPoint", doc);       // cssom-view partial
        Assert.Contains("querySelectorAll", doc);
        Assert.Contains("onclick", Model.EffectiveMembers(Model.Interfaces["HTMLElement"]).OfType<IdlAttribute>().Select(a => a.Name));
    }

    [Fact]
    public void Every_include_resolves_and_every_referenced_type_is_known()
    {
        var unknown = new SortedSet<string>();
        void Check(IdlType t)
        {
            foreach (var n in IdlModel.ReferencedNames(t))
            {
                if (!Model.IsKnownType(n))
                {
                    unknown.Add(n);
                }
            }
        }
        foreach (var i in Model.Interfaces.Values.Concat(Model.Mixins.Values))
        {
            foreach (var m in i.Members)
            {
                switch (m)
                {
                    case IdlAttribute a: Check(a.Type); break;
                    case IdlOperation o: Check(o.ReturnType); o.Arguments.ToList().ForEach(x => Check(x.Type)); break;
                    case IdlConstructor c: c.Arguments.ToList().ForEach(x => Check(x.Type)); break;
                    case IdlConst k: Check(k.Type); break;
                    case IdlCollection c: if (c.KeyType is not null) { Check(c.KeyType); } Check(c.ValueType); break;
                }
            }
        }
        foreach (var d in Model.Dictionaries.Values)
        {
            d.Members.ToList().ForEach(m => Check(m.Type));
        }
        foreach (var t in Model.Typedefs.Values)
        {
            Check(t.Type);
        }
        foreach (var c in Model.Callbacks.Values)
        {
            Check(c.ReturnType);
            c.Arguments.ToList().ForEach(x => Check(x.Type));
        }
        // The snapshot references three legacy SVG interfaces (SVGMatrix, SVGPoint, SVGRect) that no file in it defines.
        unknown.ExceptWith(["SVGMatrix", "SVGPoint", "SVGRect"]);
        Assert.Empty(unknown);
    }

    [Fact]
    public void Dictionary_inheritance_chains_end()
    {
        foreach (var d in Model.Dictionaries.Values)
        {
            var seen = new HashSet<string>();
            for (var cur = d; cur is not null; cur = cur.Parent is null ? null : Model.Dictionaries[cur.Parent])
            {
                Assert.True(seen.Add(cur.Name), "cycle at " + cur.Name);
            }
        }
        Assert.Equal("EventInit", Model.Dictionaries["CustomEventInit"].Parent);
    }

    [Fact]
    public void Snapshot_matches_its_manifest()
    {
        string manifest = System.IO.File.ReadAllText(System.IO.Path.Combine(Snapshot.Directory, "manifest.json"));
        using var doc = System.Text.Json.JsonDocument.Parse(manifest);
        Assert.Equal("3.88.1", doc.RootElement.GetProperty("version").GetString());
        foreach (var f in doc.RootElement.GetProperty("files").EnumerateObject())
        {
            string path = System.IO.Path.Combine(Snapshot.Directory, f.Name);
            string hash = System.Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(path)));
            Assert.Equal(f.Value.GetString(), hash);
        }
    }
}
