using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneWebRuntime.Build.Npm;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

public sealed class SemVerTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.4", false)]
    [InlineData("^1.2.3", "1.9.0", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.2.3", "0.2.9", true)]
    [InlineData("^0.2.3", "0.3.0", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData("^1.x", "1.4.0", true)]
    [InlineData("^0.x", "0.9.0", true)]
    [InlineData("^0.x", "1.0.0", false)]
    [InlineData("~1.2.3", "1.2.9", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("~1.2", "1.2.0", true)]
    [InlineData("~1", "1.9.9", true)]
    [InlineData("~1", "2.0.0", false)]
    [InlineData("1.x", "1.0.0", true)]
    [InlineData("1.x", "2.0.0", false)]
    [InlineData("1.2.x", "1.2.7", true)]
    [InlineData("1.2.x", "1.3.0", false)]
    [InlineData("*", "9.9.9", true)]
    [InlineData("", "0.0.1", true)]
    [InlineData(">=1.2.3 <2.0.0", "1.5.0", true)]
    [InlineData(">=1.2.3 <2.0.0", "2.0.0", false)]
    [InlineData(">1.2", "1.3.0", true)]
    [InlineData(">1.2", "1.2.9", false)]
    [InlineData("<=1.2", "1.2.9", true)]
    [InlineData("<=1.2", "1.3.0", false)]
    [InlineData("> 1.0.0", "1.0.1", true)]
    [InlineData("1.2.3 - 2.3.4", "2.3.4", true)]
    [InlineData("1.2.3 - 2.3.4", "2.3.5", false)]
    [InlineData("1.2.3 - 2.3", "2.3.9", true)]
    [InlineData("1.2.3 - 2", "2.9.9", true)]
    [InlineData("1.2.3 - 2", "3.0.0", false)]
    [InlineData("^1.0.0 || ^3.0.0", "3.1.0", true)]
    [InlineData("^1.0.0 || ^3.0.0", "2.0.0", false)]
    [InlineData("^1.0.0", "1.5.0-beta.1", false)]
    [InlineData("^1.5.0-beta.1", "1.5.0-beta.3", true)]
    [InlineData("^1.5.0-beta.1", "1.6.0-beta.1", false)]
    [InlineData("^1.5.0-beta.1", "1.5.0", true)]
    [InlineData("=1.2.3", "1.2.3", true)]
    [InlineData("v1.2.3", "1.2.3", true)]
    public void Range_satisfaction(string range, string version, bool expected)
    {
        Assert.True(SemVerRange.TryParse(range, out SemVerRange r));
        Assert.Equal(expected, r.Satisfies(SemVer.Parse(version)));
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("next")]
    [InlineData("github:user/repo")]
    [InlineData("1.2.3.4")]
    public void Non_ranges_are_rejected(string text) => Assert.False(SemVerRange.TryParse(text, out _));

    [Fact]
    public void Precedence_follows_semver_org()
    {
        string[] ordered = ["1.0.0-alpha", "1.0.0-alpha.1", "1.0.0-alpha.beta", "1.0.0-beta", "1.0.0-beta.2", "1.0.0-beta.11", "1.0.0-rc.1", "1.0.0", "2.0.0", "2.1.0", "2.1.1"];
        for (int i = 0; i + 1 < ordered.Length; i++)
        {
            Assert.True(SemVer.Parse(ordered[i]).CompareTo(SemVer.Parse(ordered[i + 1])) < 0, ordered[i] + " < " + ordered[i + 1]);
        }
    }

    private static readonly string[] Candidates = ["1.9.0", "2.0.0", "2.4.1", "2.5.0-rc.1", "3.0.0"];

    [Fact]
    public void MaxSatisfying_picks_highest_release()
    {
        Assert.True(SemVerRange.TryParse("^2.0.0", out SemVerRange r));
        SemVer? best = r.MaxSatisfying(Candidates.Select(SemVer.Parse));
        Assert.Equal("2.4.1", best!.ToString());
    }
}

public sealed class ExportsTests
{
    private static readonly HashSet<string> Browser = ["browser", "import", "module", "development"];

    private static string? Resolve(string exportsJson, string subpath, ISet<string>? conditions = null)
    {
        using JsonDocument d = JsonDocument.Parse(exportsJson);
        return ExportsResolver.ResolveExport(d.RootElement, subpath, conditions ?? Browser);
    }

    [Fact]
    public void String_and_conditions_sugar_are_the_main_entry()
    {
        Assert.Equal("./index.js", Resolve("\"./index.js\"", "."));
        Assert.Equal("./esm.js", Resolve("{\"import\":\"./esm.js\",\"require\":\"./cjs.js\"}", "."));
        Assert.Null(Resolve("\"./index.js\"", "./other"));
    }

    [Fact]
    public void Conditions_match_in_object_order()
    {
        // "browser" comes first in the object, so it wins over "import" even though both are active.
        Assert.Equal("./b.js", Resolve("{\".\":{\"browser\":\"./b.js\",\"import\":\"./i.js\",\"default\":\"./d.js\"}}", "."));
        Assert.Equal("./i.js", Resolve("{\".\":{\"import\":\"./i.js\",\"browser\":\"./b.js\"}}", "."));
        Assert.Equal("./d.js", Resolve("{\".\":{\"node\":\"./n.js\",\"default\":\"./d.js\"}}", "."));
        Assert.Null(Resolve("{\".\":{\"node\":\"./n.js\"}}", "."));
    }

    [Fact]
    public void Nested_conditions_arrays_and_null()
    {
        Assert.Equal("./dev.js", Resolve("{\".\":{\"import\":{\"development\":\"./dev.js\",\"default\":\"./prod.js\"}}}", "."));
        Assert.Equal("./ok.js", Resolve("{\".\":[{\"node\":\"./n.js\"},\"./ok.js\"]}", "."));
        Assert.Null(Resolve("{\".\":\"./a.js\",\"./private\":null}", "./private"));
    }

    [Fact]
    public void Patterns_use_the_longest_matching_prefix()
    {
        const string json = "{\"./features/*\":\"./src/f/*.js\",\"./features/private/*\":null,\"./*\":\"./lib/*\"}";
        Assert.Equal("./src/f/a.js", Resolve(json, "./features/a"));
        Assert.Null(Resolve(json, "./features/private/x"));
        Assert.Equal("./lib/z.js", Resolve(json, "./z.js"));
    }

    [Fact]
    public void Expand_lists_pattern_matches_from_the_file_list()
    {
        using JsonDocument d = JsonDocument.Parse("{\".\":\"./i.js\",\"./locales/*\":\"./loc/*.js\"}");
        string[] got = ExportsResolver.Expand(d.RootElement, Browser, ["i.js", "loc/en.js", "loc/de.js", "loc/readme.md", "other/x.js"])
            .Select(t => t.Subpath + "=" + t.Target).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["./locales/de=./loc/de.js", "./locales/en=./loc/en.js", ".=./i.js"], got);
    }

    [Fact]
    public void Imports_resolve_hash_specifiers()
    {
        using JsonDocument d = JsonDocument.Parse("{\"#dep\":{\"browser\":\"./shim.js\",\"default\":\"dep-node\"},\"#utils/*\":\"./u/*.js\"}");
        Assert.Equal("./shim.js", ExportsResolver.ResolveImport(d.RootElement, "#dep", Browser));
        Assert.Equal("./u/a.js", ExportsResolver.ResolveImport(d.RootElement, "#utils/a", Browser));
        Assert.Null(ExportsResolver.ResolveImport(d.RootElement, "#nothing", Browser));
    }
}

public sealed class TarballTests
{
    private static NpmBuildException Rejects(byte[] tgz)
    {
        return Assert.Throws<NpmBuildException>(() => TarballReader.Read(tgz, "t@1.0.0"));
    }

    [Theory]
    [InlineData("package/../evil.js")]
    [InlineData("package/a/../../evil.js")]
    [InlineData("/etc/passwd")]
    [InlineData("package//x.js")]
    [InlineData("package/a\\b.js")]
    [InlineData("C:/x.js")]
    public void Path_escapes_are_rejected(string name)
    {
        byte[] tgz = FakeRegistry.MakeRawTarball(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream([1]) });
        Assert.Equal("OWRN030", Rejects(tgz).Code);
    }

    [Theory]
    [InlineData("../../outside")]
    [InlineData("/etc/passwd")]
    [InlineData("../x")]
    public void Links_that_leave_the_package_are_rejected(string target)
    {
        byte[] tgz = FakeRegistry.MakeRawTarball(new UstarTarEntry(TarEntryType.SymbolicLink, "package/link") { LinkName = target });
        Assert.Equal("OWRN030", Rejects(tgz).Code);
    }

    [Fact]
    public void Links_inside_the_package_are_dropped_not_created()
    {
        byte[] tgz = FakeRegistry.MakeRawTarball(
            new UstarTarEntry(TarEntryType.RegularFile, "package/a.js") { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("1")) },
            new UstarTarEntry(TarEntryType.SymbolicLink, "package/alias.js") { LinkName = "a.js" });
        var skipped = new List<string>();
        SortedDictionary<string, byte[]> files = TarballReader.Read(tgz, "t@1.0.0", null, skipped);
        Assert.Equal(["a.js"], files.Keys);
        Assert.Equal(["alias.js"], skipped);
    }

    [Fact]
    public void Entry_and_size_limits_hold()
    {
        byte[] many = FakeRegistry.MakeTarball(Enumerable.Range(0, 10).Select(i => ("f" + i + ".js", new byte[] { 1 })));
        Assert.Equal("OWRN031", Assert.Throws<NpmBuildException>(() => TarballReader.Read(many, "t@1", new TarballLimits { MaxEntries = 5 })).Code);
        byte[] big = FakeRegistry.MakeTarball([("big.bin", new byte[10_000])]);
        Assert.Equal("OWRN031", Assert.Throws<NpmBuildException>(() => TarballReader.Read(big, "t@1", new TarballLimits { MaxFileBytes = 100 })).Code);
        Assert.Equal("OWRN031", Assert.Throws<NpmBuildException>(() => TarballReader.Read(big, "t@1", new TarballLimits { MaxTotalBytes = 100 })).Code);
    }

    [Fact]
    public void Garbage_is_a_typed_error()
    {
        Assert.Equal("OWRN031", Rejects(System.Text.Encoding.UTF8.GetBytes("this is not a tarball")).Code);
    }
}
