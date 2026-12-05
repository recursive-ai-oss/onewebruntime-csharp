using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Build.Npm;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>
/// A short seeded mutation run over every parser of untrusted text or bytes in the build step. Each must end in a result or in its typed
/// error, never in another exception. (Coverage-guided runs of the same entry points belong to the fuzz project.)
/// </summary>
public sealed class MutationSmokeTests
{
    private const int Rounds = 400;

    private static byte[] Mutate(Random rng, byte[] input)
    {
        var b = new List<byte>(input);
        int edits = 1 + rng.Next(4);
        for (int i = 0; i < edits && b.Count > 0; i++)
        {
            switch (rng.Next(5))
            {
                case 0: b[rng.Next(b.Count)] = (byte)rng.Next(256); break;
                case 1: b.RemoveAt(rng.Next(b.Count)); break;
                case 2: b.Insert(rng.Next(b.Count + 1), (byte)rng.Next(256)); break;
                case 3:
                    int at = rng.Next(b.Count);
                    b.RemoveRange(at, Math.Min(1 + rng.Next(64), b.Count - at));
                    break;
                default:
                    b.RemoveRange(rng.Next(b.Count), 0);
                    b.RemoveRange(b.Count - rng.Next(1, Math.Min(b.Count, 40) + 1), Math.Min(b.Count, 1));
                    break;
            }
        }

        return [.. b];
    }

    [Fact]
    public void Tarball_reader_only_fails_with_its_typed_error()
    {
        using var raw = new MemoryStream();
        using (var tar = new TarWriter(raw, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var (path, content) in new[] { ("package/package.json", "{}"), ("package/a/b.js", "export default 1;"), ("package/c.js", "x") })
            {
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, path) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)) });
            }

            tar.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, "package/l") { LinkName = "c.js" });
        }

        byte[] valid = raw.ToArray();
        var rng = new Random(20261204);
        int rejected = 0, accepted = 0;
        for (int i = 0; i < Rounds; i++)
        {
            byte[] mutated = Mutate(rng, valid);
            using var gz = new MemoryStream();
            using (var z = new GZipStream(gz, CompressionLevel.Fastest, leaveOpen: true))
            {
                z.Write(mutated);
            }

            try
            {
                TarballReader.Read(gz.ToArray(), "fuzz@1", new TarballLimits { MaxEntries = 50, MaxTotalBytes = 1 << 20, MaxFileBytes = 1 << 20 });
                accepted++;
            }
            catch (NpmBuildException)
            {
                rejected++;
            }
        }

        Assert.True(rejected > 0 && accepted + rejected == Rounds);
    }

    [Fact]
    public void Version_ranges_never_throw()
    {
        var rng = new Random(7);
        const string alphabet = "0123456789.xX*^~<>=|- v+abc\t";
        for (int i = 0; i < 5000; i++)
        {
            string s = new(Enumerable.Range(0, rng.Next(0, 24)).Select(_ => alphabet[rng.Next(alphabet.Length)]).ToArray());
            if (SemVerRange.TryParse(s, out SemVerRange r))
            {
                r.Satisfies(new SemVer(rng.Next(5), rng.Next(5), rng.Next(5)));
            }

            _ = SemVer.TryParse(s, out _);
        }
    }

    [Fact]
    public void Lock_file_and_package_json_parsers_only_fail_in_typed_ways()
    {
        var lf = new Lockfile();
        lf.Roots["a"] = ("^1", "1.0.0");
        lf.Packages["a@1.0.0"] = new LockPackage { Name = "a", Version = "1.0.0", Resolved = "https://r/a.tgz", Integrity = "sha512-AAAA" };
        byte[] valid = System.Text.Encoding.UTF8.GetBytes(lf.ToJson());
        var rng = new Random(11);
        for (int i = 0; i < Rounds; i++)
        {
            string text = System.Text.Encoding.UTF8.GetString(Mutate(rng, valid));
            Lockfile? parsed = Lockfile.TryParse(text, out _);
            _ = parsed?.IsClosed();
            try
            {
                using PackageManifest m = PackageManifest.Parse(System.Text.Encoding.UTF8.GetBytes(text));
                _ = m.Exports;
                _ = m.BrowserMap;
            }
            catch (NpmBuildException)
            {
            }
        }

        byte[] exports = System.Text.Encoding.UTF8.GetBytes("{\".\":{\"import\":\"./a.js\",\"default\":[\"./b.js\",null]},\"./f/*\":\"./g/*.js\",\"./p\":null}");
        var conditions = new HashSet<string> { "import", "browser" };
        for (int i = 0; i < Rounds; i++)
        {
            byte[] mutatedExports = Mutate(rng, exports);
            if (!System.Text.Unicode.Utf8.IsValid(mutatedExports))
            {
                continue; // PackageManifest.Parse refuses such a file before the resolver sees it
            }

            try
            {
                using JsonDocument d = JsonDocument.Parse(mutatedExports);
                ExportsResolver.ResolveExport(d.RootElement, i % 2 == 0 ? "." : "./f/x", conditions);
                _ = ExportsResolver.Expand(d.RootElement, conditions, ["g/x.js", "a.js"]).ToList();
            }
            catch (JsonException)
            {
            }
        }
    }

    [Fact]
    public async Task Hostile_javascript_never_breaks_the_build()
    {
        string[] seeds =
        [
            "if (process.env.NODE_ENV === 'production') { module.exports = require('./a.js'); } else { exports.x = require('b'); }\nObject.defineProperty(exports, 'y', { value: 1 });",
            "import { a } from './a.js'; export default a; export * from 'b'; const u = new URL('./x', import.meta.url); import('./a.js');",
            "(function (root, f) { f(exports); }(this, function (exports) { exports.z = 1; })); module.exports = { p: 1, ...require('./a') };",
        ];
        var rng = new Random(99);
        string root = Path.Combine(Path.GetTempPath(), "owr-mutate-" + Guid.NewGuid().ToString("N"));
        try
        {
            for (int i = 0; i < 120; i++)
            {
                string src = System.Text.Encoding.UTF8.GetString(Mutate(rng, System.Text.Encoding.UTF8.GetBytes(seeds[i % seeds.Length])));
                var reg = new FakeRegistry();
                reg.Add("fz", "1.0.0", new Dictionary<string, string> { ["index.js"] = src, ["a.js"] = "exports.q = 1;" }, deps: new Dictionary<string, string> { ["b"] = "1" });
                reg.Add("b", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.b = 1;" });
                var o = new NpmBuildOptions { OutputDirectory = Path.Combine(root, "o" + i), CacheDirectory = Path.Combine(root, "c" + i), Source = reg };
                o.Packages.Add(new JsPackageRequest("fz", "1.0.0"));
                NpmBuildResult r = await NpmBuild.RunAsync(o);
                Assert.True(r.Succeeded, "iteration " + i);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
