using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.TypeScript;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

public sealed class ResolutionTests
{
    private static readonly string[] s_names = { "D", "K", "ns", "renamed", "x" };

    private static string? Resolve(TestPackage p, string spec, string from = "/w/src/a.d.ts") => new ModuleResolver(p.Files).Resolve(spec, from);

    [Fact]
    public void Relative_imports_substitute_js_extensions_and_find_index_files()
    {
        var p = new TestPackage().Add("/w/src/a.d.ts", "").Add("/w/src/b.d.ts", "").Add("/w/src/c.d.mts", "").Add("/w/src/dir/index.d.ts", "").Add("/w/src/d.d.cts", "");
        Assert.Equal("/w/src/b.d.ts", Resolve(p, "./b.js"));
        Assert.Equal("/w/src/b.d.ts", Resolve(p, "./b"));
        Assert.Equal("/w/src/b.d.ts", Resolve(p, "./b.ts"));
        Assert.Equal("/w/src/c.d.mts", Resolve(p, "./c.mjs"));
        Assert.Equal("/w/src/dir/index.d.ts", Resolve(p, "./dir"));
        Assert.Equal("/w/src/d.d.cts", Resolve(p, "./d.cjs"));
        Assert.Null(Resolve(p, "./missing"));
        Assert.Equal("/w/src/b.d.ts", Resolve(p, "../src/./b.js"));
    }

    [Fact]
    public void Bare_specifiers_use_types_then_typings_then_main_then_index()
    {
        var p = new TestPackage()
            .Add("t/package.json", "{\"types\":\"lib/t.d.ts\"}").Add("t/lib/t.d.ts", "")
            .Add("y/package.json", "{\"typings\":\"y.d.ts\"}").Add("y/y.d.ts", "")
            .Add("m/package.json", "{\"main\":\"./dist/m.js\"}").Add("m/dist/m.d.ts", "")
            .Add("i/package.json", "{}").Add("i/index.d.ts", "");
        Assert.Equal("/w/node_modules/t/lib/t.d.ts", Resolve(p, "t"));
        Assert.Equal("/w/node_modules/y/y.d.ts", Resolve(p, "y"));
        Assert.Equal("/w/node_modules/m/dist/m.d.ts", Resolve(p, "m"));
        Assert.Equal("/w/node_modules/i/index.d.ts", Resolve(p, "i"));
    }

    [Fact]
    public void Exports_prefers_the_types_condition_in_file_order_and_honours_subpaths_and_patterns()
    {
        var p = new TestPackage()
            .Add("e/package.json", "{\"exports\":{\".\":{\"import\":{\"types\":\"./esm/index.d.mts\",\"default\":\"./esm/index.mjs\"},\"require\":{\"types\":\"./cjs/index.d.cts\"}},\"./sub\":{\"types\":\"./s.d.ts\",\"default\":\"./s.js\"},\"./feat/*\":\"./features/*.js\",\"./private/*\":null}}")
            .Add("e/esm/index.d.mts", "").Add("e/cjs/index.d.cts", "").Add("e/s.d.ts", "").Add("e/features/x.d.ts", "");
        Assert.Equal("/w/node_modules/e/esm/index.d.mts", Resolve(p, "e"));
        Assert.Equal("/w/node_modules/e/s.d.ts", Resolve(p, "e/sub"));
        Assert.Equal("/w/node_modules/e/features/x.d.ts", Resolve(p, "e/feat/x"));
        Assert.Null(Resolve(p, "e/nope"));
    }

    [Fact]
    public void Exports_given_as_a_string_or_a_conditions_object_mean_the_package_entry()
    {
        var p = new TestPackage()
            .Add("s/package.json", "{\"exports\":\"./main.js\"}").Add("s/main.d.ts", "")
            .Add("o/package.json", "{\"exports\":{\"types\":\"./t.d.ts\",\"default\":\"./t.js\"}}").Add("o/t.d.ts", "");
        Assert.Equal("/w/node_modules/s/main.d.ts", Resolve(p, "s"));
        Assert.Equal("/w/node_modules/o/t.d.ts", Resolve(p, "o"));
    }

    [Fact]
    public void Untyped_packages_fall_back_to_the_types_scope_and_scoped_names_are_flattened()
    {
        var p = new TestPackage()
            .Package("@types/lib", "export {};")
            .Package("@types/scope__pkg", "export {};");
        Assert.Equal("/w/node_modules/@types/lib/index.d.ts", Resolve(p, "lib"));
        Assert.Equal("/w/node_modules/@types/scope__pkg/index.d.ts", Resolve(p, "@scope/pkg"));
    }

    [Fact]
    public void Lookup_walks_up_through_enclosing_node_modules()
    {
        var p = new TestPackage()
            .Package("top", "export {};")
            .Add("/w/node_modules/a/node_modules/nested/package.json", "{\"types\":\"i.d.ts\"}").Add("/w/node_modules/a/node_modules/nested/i.d.ts", "");
        Assert.Equal("/w/node_modules/top/index.d.ts", Resolve(p, "top", "/w/node_modules/a/node_modules/nested/i.d.ts"));
        Assert.Equal("/w/node_modules/a/node_modules/nested/i.d.ts", Resolve(p, "nested", "/w/node_modules/a/x.d.ts"));
    }

    private static DeclarationProgram Program(TestPackage p) => new DeclarationProgram(p.Files);

    [Fact]
    public void Export_star_named_reexports_and_export_equals_resolve_across_files()
    {
        var p = new TestPackage()
            .Package("lib", "export * from './a'; export { b as renamed } from './b'; export { default as D } from './c'; import * as ns from './a'; export { ns };")
            .Add("lib/a.d.ts", "export declare const x: number; export declare class K {} export default 1;")
            .Add("lib/b.d.ts", "export declare function b(): void;")
            .Add("lib/c.d.ts", "declare class C {} export default C;")
            .Package("eq", "declare function f(): void; declare namespace f { const v: number; interface I {} } export = f;");
        var prog = Program(p);
        var lib = prog.LoadModule("/w/node_modules/lib/index.d.ts")!;
        var names = prog.GetExportNames(lib);
        Assert.Equal(s_names, names.OrderBy(n => n, System.StringComparer.Ordinal));
        Assert.IsType<ClassDeclaration>(prog.Resolve(prog.GetExport(lib, "D"))!.Declarations[0].Node);
        Assert.IsType<FunctionDeclaration>(prog.Resolve(prog.GetExport(lib, "renamed"))!.Declarations[0].Node);
        var ns = prog.Resolve(prog.GetExport(lib, "ns"))!;
        Assert.NotNull(prog.GetMember(ns, "x"));
        var eq = prog.LoadModule("/w/node_modules/eq/index.d.ts")!;
        Assert.NotNull(prog.GetExport(eq, "v"));
        Assert.NotNull(prog.GetExport(eq, "I"));
    }

    [Fact]
    public void Declaration_merging_collects_every_declaration_of_a_name()
    {
        var p = new TestPackage().Package("m", "export interface A { a: 1 } export interface A { b: 2 } export declare class A { c: 3 } export declare namespace A { const d: 4 }");
        var prog = Program(p);
        var a = prog.GetExport(prog.LoadModule("/w/node_modules/m/index.d.ts")!, "A")!;
        Assert.Equal(4, a.Declarations.Count);
        Assert.Single(a.Namespaces);
    }

    [Fact]
    public void Module_augmentation_and_global_augmentation_merge_where_the_names_resolve_from_the_augmenting_file()
    {
        var p = new TestPackage()
            .Package("host", "export interface Options { a: 1 }")
            .Package("plugin", "import { Options } from 'host'; export interface Extra { z: 1 } declare module 'host' { interface Options { extra: Extra } } declare global { interface HTMLElementTagNameMap { 'x-plug': Extra } }");
        var prog = Program(p);
        prog.LoadModule("/w/node_modules/host/index.d.ts");
        prog.LoadModule("/w/node_modules/plugin/index.d.ts");
        var options = prog.GetExport(prog.LoadModule("/w/node_modules/host/index.d.ts")!, "Options")!;
        Assert.Equal(2, options.Declarations.Count);
        // The augmenting declaration's own scope is the plugin file, so `Extra` resolves.
        var augmenting = options.Declarations[1];
        Assert.NotNull(prog.Lookup(augmenting.Scope, "Extra"));
        Assert.True(prog.Global.Locals.ContainsKey("HTMLElementTagNameMap"));
    }

    [Fact]
    public void Ambient_modules_declared_in_script_files_are_found_by_name()
    {
        var p = new TestPackage()
            .Add("amb/package.json", "{\"types\":\"t.d.ts\"}")
            .Add("amb/t.d.ts", "declare module 'amb' { export function f(): void; }\ndeclare module 'amb/sub' { export const s: string; }");
        var prog = Program(p);
        var scope = prog.ResolveModuleScope("amb", new SourceFile { Path = "/w/node_modules/x/i.d.ts" })!;
        Assert.NotNull(prog.GetExport(scope, "f"));
    }

    [Fact]
    public void Unresolvable_imports_are_recorded_not_thrown()
    {
        var p = new TestPackage().Package("u", "import { X } from 'nope'; export declare const a: X;");
        var prog = Program(p);
        var scope = prog.LoadModule("/w/node_modules/u/index.d.ts")!;
        Assert.Null(prog.Resolve(prog.Lookup(scope, "X")));
        Assert.Contains(prog.Unresolved, u => u.Contains("nope"));
    }

    [Fact]
    public void Circular_reexports_terminate()
    {
        var p = new TestPackage().Package("c", "export * from './a';").Add("c/a.d.ts", "export * from './b'; export { q } from './b';").Add("c/b.d.ts", "export * from './a'; export { q } from './a';");
        var prog = Program(p);
        var scope = prog.LoadModule("/w/node_modules/c/index.d.ts")!;
        Assert.Null(prog.Resolve(prog.GetExport(scope, "q")));
        Assert.DoesNotContain("nope", prog.GetExportNames(scope));
    }
}
