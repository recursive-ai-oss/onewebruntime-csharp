using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Assets;
using RecursiveAI.OneWebRuntime.Build.Npm;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Build.Tests;

/// <summary>The build step over a synthetic registry: no network, deterministic, fast.</summary>
public sealed class BuildTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "owr-build-tests-" + Guid.NewGuid().ToString("N"));

    public BuildTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private NpmBuildOptions Options(FakeRegistry registry, string name = "run", string environment = "development", bool offline = false, params (string Name, string Range)[] packages)
    {
        string root = Path.Combine(_dir, name);
        Directory.CreateDirectory(root);
        var o = new NpmBuildOptions
        {
            OutputDirectory = Path.Combine(root, "out"),
            CacheDirectory = Path.Combine(_dir, "cache"),
            LockFilePath = Path.Combine(root, "onewebruntime.lock.json"),
            Environment = environment,
            Offline = offline,
            Source = registry,
        };
        foreach (var (n, r) in packages)
        {
            o.Packages.Add(new JsPackageRequest(n, r));
        }

        return o;
    }

    private static string Eval(NpmBuildResult r, string module, string expression = "globalThis.result")
    {
        var archive = new Archive(r.ArchivePath!);
        var host = new ImportMapHost(archive, r.ImportMapJson).Add("/app/main.js", module);
        var engine = new ScriptEngine(new ScriptEngineOptions { Host = host });
        engine.EvaluateModule("/app/main.js");
        return engine.ToDisplayString(engine.Evaluate(expression));
    }

    [Fact]
    public async Task Resolves_ranges_picks_latest_when_it_satisfies_and_locks()
    {
        var reg = new FakeRegistry();
        reg.Add("leaf", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = '1.0.0';" });
        reg.Add("leaf", "1.4.0", new Dictionary<string, string> { ["index.js"] = "exports.v = '1.4.0';" });
        reg.Add("leaf", "2.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = '2.0.0';" });
        reg.Add("app-lib", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('leaf').v;" }, deps: new Dictionary<string, string> { ["leaf"] = "^1.0.0" });
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("app-lib", "1.0.0")));
        Assert.True(r.Succeeded);
        Assert.True(r.LockFileChanged);
        Lockfile lf = Lockfile.TryParse(r.LockFileText, out _)!;
        Assert.Equal(["app-lib@1.0.0", "leaf@1.4.0"], lf.Packages.Keys);
        Assert.Equal("1.4.0", lf.Packages["app-lib@1.0.0"].Dependencies["leaf"]);
        Assert.StartsWith("sha512-", lf.Packages["leaf@1.4.0"].Integrity, StringComparison.Ordinal);
        Assert.Equal("1.4.0", Eval(r, "import { v } from 'app-lib'; globalThis.result = v;"));
    }

    [Fact]
    public async Task Entry_maps_the_bare_specifier_to_the_named_file_and_a_missing_file_is_an_error()
    {
        var reg = new FakeRegistry();
        reg.Add("two-builds", "1.0.0", new Dictionary<string, string> { ["index.js"] = "export const v = 'bundler';", ["dist/browser.js"] = "export const v = 'browser';" }, manifestExtra: "\"type\":\"module\"");
        NpmBuildOptions o = Options(reg, packages: ("two-builds", "1.0.0"));
        o.Packages.Clear();
        o.Packages.Add(new JsPackageRequest("two-builds", "1.0.0", "dist/browser.js"));
        NpmBuildResult r = await NpmBuild.RunAsync(o);
        Assert.Equal("browser", Eval(r, "import { v } from 'two-builds'; globalThis.result = v;"));

        NpmBuildOptions bad = Options(reg, "bad", packages: ("two-builds", "1.0.0"));
        bad.Packages.Clear();
        bad.Packages.Add(new JsPackageRequest("two-builds", "1.0.0", "dist/nope.js"));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(bad));
        Assert.Equal("OWRN051", e.Code);
    }

    [Fact]
    public async Task Assets_embeds_the_files_the_patterns_match_and_a_pattern_that_matches_nothing_is_an_error()
    {
        var reg = new FakeRegistry();
        reg.Add("icons", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "export const v = 1;",
            ["assets/icons/a.svg"] = "<svg id=a/>",
            ["assets/icons/b.svg"] = "<svg id=b/>",
            ["assets/icons/LICENSE"] = "MIT",
            ["assets/deep/x/y.svg"] = "<svg id=y/>",
        }, manifestExtra: "\"type\":\"module\"");
        NpmBuildOptions o = Options(reg, packages: ("icons", "1.0.0"));
        o.Packages.Clear();
        o.Packages.Add(new JsPackageRequest("icons", "1.0.0", null, "assets/icons/a.svg;assets/icons/LICENSE;assets/deep/**/*.svg"));
        NpmBuildResult r = await NpmBuild.RunAsync(o);
        var archive = new Archive(r.ArchivePath!);
        string[] names = archive.Names.Where(n => n.Contains("assets/", StringComparison.Ordinal)).Select(n => n[(n.IndexOf("assets/", StringComparison.Ordinal))..]).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["assets/deep/x/y.svg", "assets/icons/LICENSE", "assets/icons/a.svg"], names);

        NpmBuildOptions bad = Options(reg, "bad", packages: ("icons", "1.0.0"));
        bad.Packages.Clear();
        bad.Packages.Add(new JsPackageRequest("icons", "1.0.0", null, "assets/nothing/*.svg"));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(bad));
        Assert.Equal("OWRN052", e.Code);
    }

    [Fact]
    public async Task Overlapping_ranges_share_one_copy_and_conflicting_ranges_get_scoped_copies()
    {
        var reg = new FakeRegistry();
        reg.Add("leaf", "1.2.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 'leaf1';" });
        reg.Add("leaf", "1.5.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 'leaf1.5';" });
        reg.Add("leaf", "2.1.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 'leaf2';" });
        reg.Add("old-user", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('leaf').v;" }, deps: new Dictionary<string, string> { ["leaf"] = "^1.0.0" });
        reg.Add("old-user-b", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('leaf').v;" }, deps: new Dictionary<string, string> { ["leaf"] = ">=1.2.0 <2" });
        reg.Add("new-user", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('leaf').v;" }, deps: new Dictionary<string, string> { ["leaf"] = "^2.0.0" });
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: [("old-user", "1.0.0"), ("old-user-b", "1.0.0"), ("new-user", "1.0.0")]));
        Lockfile lf = Lockfile.TryParse(r.LockFileText, out _)!;
        Assert.Equal(["leaf@1.5.0", "leaf@2.1.0"], lf.Packages.Keys.Where(k => k.StartsWith("leaf@", StringComparison.Ordinal)));
        Assert.Equal("1.5.0", lf.Packages["old-user@1.0.0"].Dependencies["leaf"]);
        Assert.Equal("1.5.0", lf.Packages["old-user-b@1.0.0"].Dependencies["leaf"]);
        Assert.Equal("2.1.0", lf.Packages["new-user@1.0.0"].Dependencies["leaf"]);

        using JsonDocument map = JsonDocument.Parse(r.ImportMapJson);
        JsonElement scopes = map.RootElement.GetProperty("scopes");
        Assert.Equal("/_npm/leaf@1.5.0/index.js", scopes.GetProperty("/_npm/old-user@1.0.0/").GetProperty("leaf").GetString());
        Assert.Equal("/_npm/leaf@2.1.0/index.js", scopes.GetProperty("/_npm/new-user@1.0.0/").GetProperty("leaf").GetString());
        Assert.Equal("leaf1.5|leaf2", Eval(r, "import { v as a } from 'old-user'; import { v as b } from 'new-user'; globalThis.result = a + '|' + b;"));
    }

    [Fact]
    public async Task Peers_optional_dependencies_and_platform_binaries()
    {
        var reg = new FakeRegistry();
        reg.Add("host-lib", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 1;" });
        reg.Add("needs-peer", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('host-lib').v;" },
            peers: new Dictionary<string, string> { ["host-lib"] = "^1.0.0", ["maybe"] = "*" }, optionalPeers: ["maybe"],
            optional: new Dictionary<string, string> { ["native-bin"] = "^1.0.0", ["absent"] = "^1.0.0" });
        reg.Add("native-bin", "1.0.0", platformRestricted: true);
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("needs-peer", "1.0.0")));
        Lockfile lf = Lockfile.TryParse(r.LockFileText, out _)!;
        Assert.Contains("host-lib@1.0.0", lf.Packages.Keys);
        Assert.DoesNotContain("native-bin@1.0.0", lf.Packages.Keys);
        Assert.False(lf.Packages["needs-peer@1.0.0"].Dependencies.ContainsKey("maybe"));
        Assert.Equal(2, r.Diagnostics.Count(d => d.Code == "OWRN014"));
        Assert.Equal("1", Eval(r, "import { v } from 'needs-peer'; globalThis.result = String(v);"));
    }

    [Fact]
    public async Task Missing_version_and_unsupported_specs_are_reported_with_codes()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0");
        Assert.Equal("OWRN012", (await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(Options(reg, packages: ("a", "^9.0.0"))))).Code);
        Assert.Equal("OWRN012", (await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(Options(reg, "r2", packages: ("nope", "1.0.0"))))).Code);
        Assert.Equal("OWRN013", (await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(Options(reg, "r3", packages: ("a", "github:user/repo"))))).Code);
        Assert.Equal("OWRN001", (await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(Options(reg, "r4")))).Code);
    }

    [Fact]
    public async Task Tampered_tarball_fails_integrity_and_nothing_is_used()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 1;" });
        reg.Tamper = (_, data) =>
        {
            byte[] copy = (byte[])data.Clone();
            copy[^5] ^= 0x55;
            return copy;
        };
        NpmBuildOptions o = Options(reg, packages: ("a", "1.0.0"));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(o));
        Assert.Equal("OWRN020", e.Code);
        Assert.False(File.Exists(Path.Combine(o.OutputDirectory, "assets.zip")));
        // The bad bytes were not cached: a later honest registry works.
        reg.Tamper = null;
        Assert.True((await NpmBuild.RunAsync(o)).Succeeded);
    }

    [Fact]
    public async Task A_corrupted_cache_entry_is_detected_and_replaced()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 1;" });
        NpmBuildOptions o = Options(reg, packages: ("a", "1.0.0"));
        await NpmBuild.RunAsync(o);
        string tgz = Directory.GetFiles(Path.Combine(o.CacheDirectory, "tarballs")).Single();
        File.WriteAllBytes(tgz, System.Text.Encoding.UTF8.GetBytes("corrupt"));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(o));
        Assert.Equal("OWRN020", e.Code);
        Assert.False(File.Exists(tgz));
        Assert.True((await NpmBuild.RunAsync(o)).Succeeded);
    }

    [Fact]
    public async Task A_hostile_tarball_is_rejected_whole()
    {
        var reg = new FakeRegistry();
        reg.AddRaw("evil", "1.0.0", FakeRegistry.MakeTarball([("package.json", System.Text.Encoding.UTF8.GetBytes("{\"name\":\"evil\",\"version\":\"1.0.0\"}")), ("../../escape.js", [1])]));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(Options(reg, packages: ("evil", "1.0.0"))));
        Assert.Equal("OWRN030", e.Code);
    }

    [Fact]
    public async Task Lock_file_makes_the_second_build_offline_and_byte_identical()
    {
        var reg = new FakeRegistry();
        reg.Add("leaf", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 1;", ["data.json"] = "{\"x\":1}" });
        reg.Add("app-lib", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = require('leaf').v + require('./data.json').x;", ["data.json"] = "{\"x\":41}" }, deps: new Dictionary<string, string> { ["leaf"] = "^1" });
        NpmBuildOptions o1 = Options(reg, "one", packages: ("app-lib", "1.0.0"));
        NpmBuildResult r1 = await NpmBuild.RunAsync(o1);
        int packuments = reg.PackumentRequests;
        Assert.True(packuments > 0);

        // Second build: a new output directory, the committed lock file, no registry at all.
        NpmBuildOptions o2 = Options(reg, "two", offline: true, packages: ("app-lib", "1.0.0"));
        File.Copy(o1.LockFilePath!, o2.LockFilePath!);
        o2.Source = null;
        o2.CacheDirectory = o1.CacheDirectory;
        NpmBuildResult r2 = await NpmBuild.RunAsync(o2);
        Assert.False(r2.LockFileChanged);
        Assert.Equal(File.ReadAllBytes(r1.ArchivePath!), File.ReadAllBytes(r2.ArchivePath!));
        Assert.Equal(r1.ImportMapJson, r2.ImportMapJson);
        Assert.Equal(File.ReadAllBytes(Path.Combine(o1.OutputDirectory, "packages.json")), File.ReadAllBytes(Path.Combine(o2.OutputDirectory, "packages.json")));
        Assert.Equal(packuments, reg.PackumentRequests);
        Assert.Equal("42", Eval(r2, "import { v } from 'app-lib'; globalThis.result = String(v);"));
    }

    [Fact]
    public async Task Offline_with_an_empty_cache_fails_clearly()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0");
        NpmBuildOptions o = Options(reg, offline: true, packages: ("a", "1.0.0"));
        NpmBuildException e = await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(o));
        Assert.Equal("OWRN011", e.Code);
        Assert.Contains("Offline", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changed_request_re_resolves_and_locked_mode_refuses_to()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 1;" });
        reg.Add("a", "1.1.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 2;" });
        NpmBuildOptions o = Options(reg, packages: ("a", "1.0.0"));
        await NpmBuild.RunAsync(o);
        o.Packages.Clear();
        o.Packages.Add(new JsPackageRequest("a", "^1.0.0"));
        o.LockedMode = true;
        Assert.Equal("OWRN061", (await Assert.ThrowsAsync<NpmBuildException>(() => NpmBuild.RunAsync(o))).Code);
        o.LockedMode = false;
        NpmBuildResult r = await NpmBuild.RunAsync(o);
        Assert.True(r.LockFileChanged);
        // The range changed but the locked 1.0.0 still satisfies it, so the lock keeps it: updates are explicit.
        Assert.Contains("\"range\": \"^1.0.0\"", r.LockFileText, StringComparison.Ordinal);
        Assert.Contains("\"version\": \"1.0.0\"", r.LockFileText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Existing_package_json_dependencies_are_honoured()
    {
        var reg = new FakeRegistry();
        reg.Add("a", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 'a';" });
        reg.Add("b", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.v = 'b';" });
        NpmBuildOptions o = Options(reg, packages: ("b", "1.0.0"));
        o.PackageJsonPath = Path.Combine(_dir, "package.json");
        File.WriteAllText(o.PackageJsonPath, "{\"dependencies\":{\"a\":\"^1.0.0\"},\"devDependencies\":{\"zzz\":\"1\"}}");
        NpmBuildResult r = await NpmBuild.RunAsync(o);
        Assert.Equal("a|b", Eval(r, "import { v as a } from 'a'; import { v as b } from 'b'; globalThis.result = a + '|' + b;"));
    }

    [Fact]
    public async Task Exports_conditions_pick_the_browser_import_build_and_patterns_are_expanded()
    {
        var reg = new FakeRegistry();
        reg.Add("dual", "1.0.0", new Dictionary<string, string>
        {
            ["esm.js"] = "export default 'esm'; export const kind = 'esm';",
            ["cjs.cjs"] = "exports.kind = 'cjs';",
            ["node.js"] = "export const kind = 'node';",
            ["feat/a.js"] = "export const name = 'a';",
            ["feat/b.js"] = "export const name = 'b';",
            ["secret.js"] = "export const name = 's';",
        }, manifestExtra: "\"type\":\"module\",\"exports\":{\".\":{\"node\":\"./node.js\",\"import\":\"./esm.js\",\"require\":\"./cjs.cjs\"},\"./features/*\":\"./feat/*.js\",\"./secret\":null}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("dual", "1.0.0")));
        using JsonDocument map = JsonDocument.Parse(r.ImportMapJson);
        JsonElement imports = map.RootElement.GetProperty("imports");
        Assert.Equal("/_npm/dual@1.0.0/esm.js", imports.GetProperty("dual").GetString());
        Assert.Equal("/_npm/dual@1.0.0/feat/a.js", imports.GetProperty("dual/features/a").GetString());
        Assert.Equal("/_npm/dual@1.0.0/feat/b.js", imports.GetProperty("dual/features/b").GetString());
        Assert.False(imports.TryGetProperty("dual/secret", out _));
        var archive = new Archive(r.ArchivePath!);
        Assert.False(archive.Has("_npm/dual@1.0.0/node.js"));
        Assert.False(archive.Has("_npm/dual@1.0.0/secret.js"));
        Assert.Equal("esm|a", Eval(r, "import d, { kind } from 'dual'; import { name } from 'dual/features/a'; globalThis.result = kind + '|' + name;"));
    }

    [Fact]
    public async Task Legacy_packages_use_browser_module_main_and_the_browser_file_map()
    {
        var reg = new FakeRegistry();
        reg.Add("legacy", "1.0.0", new Dictionary<string, string>
        {
            ["main.js"] = "exports.v = 'main';",
            ["mod.js"] = "import { w } from './lib/helper'; export const v = 'module+' + w;",
            ["lib/helper.js"] = "export const w = 'helper';",
            ["lib/node-only.js"] = "exports.w = 'node';",
        }, manifestExtra: "\"main\":\"main.js\",\"module\":\"mod.js\",\"browser\":{\"./lib/helper.js\":\"./lib/node-only.js\"}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("legacy", "1.0.0")));
        using JsonDocument map = JsonDocument.Parse(r.ImportMapJson);
        Assert.Equal("/_npm/legacy@1.0.0/mod.js", map.RootElement.GetProperty("imports").GetProperty("legacy").GetString());
        Assert.Equal("/_npm/legacy@1.0.0/", map.RootElement.GetProperty("imports").GetProperty("legacy/").GetString());
        Assert.Equal("module+node", Eval(r, "import { v } from 'legacy'; globalThis.result = v;"));
    }

    [Fact]
    public async Task Cjs_shapes_become_modules_with_named_exports_and_interop()
    {
        var reg = new FakeRegistry();
        reg.Add("shapes", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "exports.alpha = 1; module.exports.beta = function () { return 2; }; Object.defineProperty(exports, 'gamma', { enumerable: true, get() { return 3; } });",
            ["babel.js"] = "\"use strict\"; Object.defineProperty(exports, \"__esModule\", { value: true }); exports.default = 'dflt'; exports.named = 'nm';",
            ["object.js"] = "var x = 5; module.exports = { one: 1, two: x, 'str-key': 3, method() { return 4; } };",
            ["fn.js"] = "module.exports = function f() { return 'called'; }; module.exports.extra = 'e';",
            ["reexport.js"] = "module.exports = require('./lib/impl');",
            ["lib/impl.js"] = "exports.p = 'P'; exports.q = 'Q';",
            ["star.js"] = "var tslib = { __exportStar: function (m, e) { for (var k in m) { e[k] = m[k]; } } }; tslib.__exportStar(require('./lib/impl'), exports); exports.own = 'O';",
            ["json.js"] = "module.exports = { cfg: require('./cfg.json') };",
            ["cfg.json"] = "{\"x\": 5, \"list\": [1, 2]}",
            ["annotated.js"] = "0 && (module.exports = { late: 0 }); (function () { exports.late = 'L'; })();",
            ["umd.js"] = "(function (root, factory) { if (typeof define === 'function' && define.amd) { define([], factory); } else if (typeof exports === 'object') { factory(exports); } else { factory(root.lib = {}); } }(this, function (exports) { exports.umd = 'U'; }));",
            ["top-return.js"] = "if (typeof process === 'undefined') { exports.early = true; return; } exports.early = false;",
            ["this-exports.js"] = "this.viaThis = 'T';",
        }, manifestExtra: "\"exports\":{\".\":\"./index.js\",\"./babel\":\"./babel.js\",\"./object\":\"./object.js\",\"./fn\":\"./fn.js\",\"./reexport\":\"./reexport.js\",\"./star\":\"./star.js\",\"./json\":\"./json.js\",\"./annotated\":\"./annotated.js\",\"./umd\":\"./umd.js\",\"./top-return\":\"./top-return.js\",\"./this\":\"./this-exports.js\"}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("shapes", "1.0.0")));
        Assert.True(r.Succeeded, string.Join("\n", r.Diagnostics));
        string module = """
            import def, { alpha, beta, gamma } from 'shapes';
            import * as babelNs from 'shapes/babel';
            import babelDefault, { named } from 'shapes/babel';
            import objDefault, { one, two, method } from 'shapes/object';
            import fn, { extra } from 'shapes/fn';
            import { p, q } from 'shapes/reexport';
            import { p as sp, own } from 'shapes/star';
            import jsonDefault from 'shapes/json';
            import { late } from 'shapes/annotated';
            import { umd } from 'shapes/umd';
            import { early } from 'shapes/top-return';
            import { viaThis } from 'shapes/this';
            globalThis.result = JSON.stringify({
              a: [alpha, beta(), gamma, def.alpha],
              babel: [babelDefault, named, babelNs.default],
              obj: [one, two, method(), objDefault['str-key']],
              fn: [fn(), extra],
              re: [p, q], star: [sp, own], json: jsonDefault.cfg.list, late, umd, early, viaThis,
            });
            """;
        Assert.Equal(
            "{\"a\":[1,2,3,1],\"babel\":[\"dflt\",\"nm\",\"dflt\"],\"obj\":[1,5,4,3],\"fn\":[\"called\",\"e\"],\"re\":[\"P\",\"Q\"],\"star\":[\"P\",\"O\"],\"json\":[1,2],\"late\":\"L\",\"umd\":\"U\",\"early\":true,\"viaThis\":\"T\"}",
            Eval(r, module));
    }

    [Fact]
    public async Task Process_env_node_env_is_replaced_and_dead_requires_are_not_emitted()
    {
        var reg = new FakeRegistry();
        reg.Add("selector", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "'use strict';\nif (process.env.NODE_ENV === 'production') {\n  module.exports = require('./prod.js');\n} else {\n  module.exports = require('./dev.js');\n}\n",
            ["prod.js"] = "exports.mode = 'prod'; exports.flag = process.env.NODE_ENV !== 'production' ? 'dev-only' : 'prod-only';",
            ["dev.js"] = "exports.mode = 'dev'; exports.flag = process.env.NODE_ENV !== 'production' ? 'dev-only' : 'prod-only'; exports.t = (process.env.NODE_ENV === 'production') ? 1 : 2; exports.l = process.env.NODE_ENV !== 'production' && require('./dev-helper.js');",
            ["dev-helper.js"] = "module.exports = 'helper';",
        }, manifestExtra: "\"exports\":{\".\":\"./index.js\"}");
        NpmBuildResult dev = await NpmBuild.RunAsync(Options(reg, "dev", "development", packages: ("selector", "1.0.0")));
        Assert.Equal("dev|dev-only|2|helper", Eval(dev, "import { mode, flag, t, l } from 'selector'; globalThis.result = [mode, flag, t, l].join('|');"));
        Assert.True(new Archive(dev.ArchivePath!).Has("_npm/selector@1.0.0/dev.js"));
        Assert.False(new Archive(dev.ArchivePath!).Has("_npm/selector@1.0.0/prod.js"));

        NpmBuildResult prod = await NpmBuild.RunAsync(Options(reg, "prod", "production", packages: ("selector", "1.0.0")));
        Assert.Equal("prod|prod-only", Eval(prod, "import { mode, flag } from 'selector'; globalThis.result = [mode, flag].join('|');"));
        var archive = new Archive(prod.ArchivePath!);
        Assert.False(archive.Has("_npm/selector@1.0.0/dev.js"));
        Assert.DoesNotContain("process.env", archive.Text("_npm/selector@1.0.0/prod.js"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dynamic_require_unresolved_and_builtin_requires_are_diagnosed_and_throw_when_run()
    {
        var reg = new FakeRegistry();
        reg.Add("quirks", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "exports.dyn = function (n) { return require(n); }; exports.fs = function () { try { return require('fs'); } catch (e) { return e.code; } };" +
                           " exports.gone = function () { try { return require('./missing'); } catch (e) { return e.code; } }; exports.ok = 'fine';",
        });
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("quirks", "1.0.0")));
        Assert.Contains(r.Diagnostics, d => d.Code == "OWRN040" && d.File == "quirks@1.0.0/index.js" && d.Line == 1);
        Assert.Contains(r.Diagnostics, d => d.Code == "OWRN043" && d.Severity == BuildSeverity.Info);
        Assert.Contains(r.Diagnostics, d => d.Code == "OWRN042");
        Assert.True(r.Succeeded);
        Assert.Equal("MODULE_NOT_FOUND|MODULE_NOT_FOUND|fine", Eval(r, "import { fs, gone, ok } from 'quirks'; globalThis.result = [fs(), gone(), ok].join('|');"));
    }

    [Fact]
    public async Task Unparseable_files_are_embedded_unchanged_with_a_diagnostic()
    {
        var reg = new FakeRegistry();
        reg.Add("broken", "1.0.0", new Dictionary<string, string> { ["index.js"] = "export const = ;", ["ok.js"] = "export const ok = 1;" }, manifestExtra: "\"exports\":{\".\":\"./ok.js\",\"./broken\":\"./index.js\"}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("broken", "1.0.0")));
        Assert.Contains(r.Diagnostics, d => d.Code == "OWRN041" && d.File == "broken@1.0.0/index.js");
        Assert.Equal("export const = ;", new Archive(r.ArchivePath!).Text("_npm/broken@1.0.0/index.js"));
    }

    [Fact]
    public async Task Relative_esm_imports_without_extensions_and_asset_references_are_followed()
    {
        var reg = new FakeRegistry();
        reg.Add("web", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "import { a } from './lib/a';\nexport const a2 = a; export const iconUrl = () => new URL('./icon.svg', import.meta.url).pathname; export const lazy = () => import('./lazy.js');",
            ["lib/a.js"] = "export const a = 'A';",
            ["lazy.js"] = "export default 'lazy';",
            ["icon.svg"] = "<svg/>",
            ["theme.css"] = "@import './base.css'; @font-face { src: url('./fonts/f.woff2?v=1') } .x { background: url(data:image/png;base64,AAAA) }",
            ["base.css"] = "body{}",
            ["fonts/f.woff2"] = "FONT",
            ["unused.js"] = "export const nope = 1;",
        }, manifestExtra: "\"type\":\"module\",\"exports\":{\".\":\"./index.js\",\"./theme.css\":\"./theme.css\"}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("web", "1.0.0")));
        var archive = new Archive(r.ArchivePath!);
        Assert.Contains("\"./lib/a.js\"", archive.Text("_npm/web@1.0.0/index.js"), StringComparison.Ordinal);
        foreach (string f in new[] { "lib/a.js", "lazy.js", "icon.svg", "theme.css", "base.css", "fonts/f.woff2" })
        {
            Assert.True(archive.Has("_npm/web@1.0.0/" + f), f);
        }

        Assert.False(archive.Has("_npm/web@1.0.0/unused.js"));
        Assert.Equal("A", Eval(r, "import { a2 } from 'web'; globalThis.result = a2;"));
    }

    [Fact]
    public async Task Imports_field_self_reference_and_hoisted_peers_resolve()
    {
        var reg = new FakeRegistry();
        reg.Add("react-like", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.id = 'host';" });
        reg.Add("widget", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "import { id } from 'react-like'; import { helper } from '#internal'; import { sub } from 'widget/sub'; export const r = [id, helper, sub].join('+');",
            ["internal.js"] = "export const helper = 'internal';",
            ["sub.js"] = "export const sub = 'sub';",
        }, manifestExtra: "\"type\":\"module\",\"exports\":{\".\":\"./index.js\",\"./sub\":\"./sub.js\"},\"imports\":{\"#internal\":\"./internal.js\"}");
        // react-like is a root but not a declared dependency of widget: it resolves as a hoisted package.
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: [("widget", "1.0.0"), ("react-like", "1.0.0")]));
        Assert.True(r.Succeeded);
        Assert.Equal("host+internal+sub", Eval(r, "import { r } from 'widget'; globalThis.result = r;"));
    }

    [Fact]
    public async Task Two_builds_of_the_same_input_are_byte_identical()
    {
        var reg = new FakeRegistry();
        reg.Add("x", "1.0.0", new Dictionary<string, string> { ["index.js"] = "exports.a = 1; exports.b = require('./y');", ["y.js"] = "module.exports = 2;" });
        NpmBuildResult a = await NpmBuild.RunAsync(Options(reg, "first", packages: ("x", "1.0.0")));
        NpmBuildResult b = await NpmBuild.RunAsync(Options(reg, "second", packages: ("x", "1.0.0")));
        Assert.Equal(File.ReadAllBytes(a.ArchivePath!), File.ReadAllBytes(b.ArchivePath!));
        Assert.Equal(a.LockFileText, b.LockFileText);
        Assert.Equal(a.ImportMapJson, b.ImportMapJson);
    }

    [Fact]
    public async Task Declaration_files_and_manifests_are_extracted_for_the_proxy_generator()
    {
        var reg = new FakeRegistry();
        reg.Add("typed", "1.0.0", new Dictionary<string, string>
        {
            ["index.js"] = "export const x = 1;",
            ["index.d.ts"] = "export declare const x: number;",
            ["custom-elements.json"] = "{\"schemaVersion\":\"1.0.0\",\"modules\":[]}",
        }, manifestExtra: "\"type\":\"module\",\"main\":\"index.js\",\"types\":\"index.d.ts\",\"customElements\":\"custom-elements.json\"");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("typed", "1.0.0")));
        Assert.Contains(r.Declarations, d => d.Kind == "dts" && d.PackagePath == "index.d.ts" && File.ReadAllText(d.Path).Contains("number", StringComparison.Ordinal));
        Assert.Contains(r.Declarations, d => d.Kind == "custom-elements" && d.PackagePath == "custom-elements.json");
        using JsonDocument idx = JsonDocument.Parse(File.ReadAllText(r.PackageIndexPath!));
        JsonElement p = idx.RootElement.GetProperty("packages")[0];
        Assert.Equal("typed", p.GetProperty("name").GetString());
        Assert.True(p.GetProperty("root").GetBoolean());
        Assert.Equal("index.d.ts", p.GetProperty("types").GetString());
        Assert.Equal("custom-elements.json", p.GetProperty("customElements").GetString());
    }

    [Fact]
    public async Task The_runtime_reader_serves_the_archive_and_refuses_odd_paths()
    {
        var reg = new FakeRegistry();
        reg.Add("lib", "1.2.3", new Dictionary<string, string> { ["index.js"] = "export const x = 1;", ["style.css"] = "a{}", ["font.woff2"] = "F" }, manifestExtra: "\"type\":\"module\",\"exports\":{\".\":\"./index.js\",\"./style.css\":\"./style.css\",\"./font\":\"./font.woff2\"}");
        NpmBuildResult r = await NpmBuild.RunAsync(Options(reg, packages: ("lib", "1.2.3")));
        // FromStream copies the bytes and leaves the stream to its caller: close the file before the test directory is deleted.
        using FileStream file = File.OpenRead(r.ArchivePath!);
        using EmbeddedAssetArchive a = EmbeddedAssetArchive.FromStream(file);
        Assert.Equal("/_npm/", a.BasePath);
        Assert.Equal(r.ImportMapJson, a.ImportMapJson);
        Assert.True(a.TryGet("/_npm/lib@1.2.3/index.js?v=1#x", out EmbeddedAsset js));
        Assert.Equal("text/javascript", js.ContentType);
        Assert.Equal("export const x = 1;", System.Text.Encoding.UTF8.GetString(js.Content.Span));
        Assert.True(a.TryGet(new Uri("app://host/_npm/lib@1.2.3/style.css"), out EmbeddedAsset css));
        Assert.Equal("text/css", css.ContentType);
        Assert.True(a.TryGet("/_npm/lib@1.2.3/font.woff2", out EmbeddedAsset font));
        Assert.Equal("font/woff2", font.ContentType);
        foreach (string bad in new[] { "/_npm/lib@1.2.3/../lib@1.2.3/index.js", "/_npm/lib@1.2.3/%2e%2e/x", "/_npm\\lib@1.2.3/index.js", "_npm/lib@1.2.3/index.js", "/nope.js", "/_npm/lib@1.2.3/index.js%00" })
        {
            Assert.False(a.TryGet(bad, out _), bad);
        }

        Assert.Contains("/_npm/lib@1.2.3/index.js", a.Paths);
    }

    [Fact]
    public void Integrity_helper_uses_the_strongest_hash_and_rejects_unknown_ones()
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes("hello");
        string good512 = "sha512-" + Convert.ToBase64String(SHA512.HashData(data));
        string good256 = "sha256-" + Convert.ToBase64String(SHA256.HashData(data));
        Assert.True(Integrity.Verify(data, good512));
        Assert.True(Integrity.Verify(data, good256));
        Assert.False(Integrity.Verify(data, "sha512-" + Convert.ToBase64String(SHA512.HashData(System.Text.Encoding.UTF8.GetBytes("other")))));
        Assert.False(Integrity.Verify(data, good256 + " sha512-AAAA"), "the strongest algorithm decides");
        Assert.False(Integrity.Verify(data, "md5-AAAA"));
        Assert.False(Integrity.Verify(data, "sha1-" + Convert.ToBase64String(SHA256.HashData(data)[..20])), "sha1 is not accepted");
    }
}
