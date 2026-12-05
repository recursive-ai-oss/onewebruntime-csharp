using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.Mapping;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>The mapping rules of docs/proxies.md, one behaviour per test. Each generated source also has to compile with warnings as errors.</summary>
public sealed class MappingTests
{
    private static MappingResult Map(string dts, out string source, string? manifest = null)
    {
        var p = new TestPackage().Package("pkg", dts, manifest);
        var result = p.Generate("pkg", out source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        return result;
    }

    [Fact]
    public void Primitives_promises_callbacks_and_optionals_map_to_typed_csharp()
    {
        Map("export declare function add(a: number, b?: number): number; export declare function wait(ms: number): Promise<void>; export declare function load(url: string): Promise<boolean>; export declare function on(cb: (x: string, n: number) => void, done?: () => number): () => void; export declare function big(x: bigint, d: Date): void; export declare function flag(f: boolean): boolean;", out string s);
        Assert.Contains("public static double Add(double a, double? b = default)", s);
        Assert.Contains("public static global::System.Threading.Tasks.Task Wait(double ms)", s);
        Assert.Contains("InvokeExportAsync(\"pkg\", \"wait\"", s);
        Assert.Contains("Task<bool> Load(string url)", s);
        Assert.Contains("global::System.Action On(global::System.Action<string, double> cb, global::System.Func<double>? done = default)", s);
        Assert.Contains("void Big(global::System.Numerics.BigInteger x, global::System.DateTimeOffset d)", s);
    }

    [Fact]
    public void String_literal_unions_become_enums_at_the_top_of_a_member_and_strings_below_it()
    {
        var r = Map("export declare class W { size: 'small' | 'large'; maybe?: 'a' | 'b'; list: ('x' | 'y')[]; set(mode: 'on' | 'off', flag?: 'on' | 'off'): void; }", out string s);
        Assert.Contains("public enum WSize", s);
        Assert.Contains("public WSize Size", s);
        Assert.Contains("WMaybe? Maybe", s);
        Assert.Contains("IReadOnlyList<string> List", s);
        Assert.Contains("WSizeJs.FromJs(", s);
        Assert.Contains("WSizeJs.ToJs(value)", s);
        Assert.Equal(0, r.Stats.Fallback);
    }

    [Fact]
    public void Named_string_unions_become_enums_named_after_the_alias_and_one_enum_serves_every_use()
    {
        Map("export type Theme = 'light' | 'dark'; export declare function a(t: Theme): void; export declare function b(): Theme; export declare const c: Theme;", out string s);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(s, "public enum Theme\\b"));
        Assert.Contains("ThemeJs.ToJs(t)", s);
    }

    [Fact]
    public void Other_unions_become_a_small_union_type_or_nullable_and_wide_ones_fall_back()
    {
        var r = Map("export declare function f(a: string | number, b: string | null, c: number | string | boolean | undefined, d: string | number | boolean | bigint | symbol | object[]): void; export declare function g(x: 1 | 2 | 3): void; export declare function h(x: true | false): void;", out string s);
        Assert.Contains("Union<string, double> a", s);
        Assert.Contains("string? b", s);
        Assert.Contains("Union<double, string, bool>? c", s);
        Assert.Contains("JsValue d", s);
        Assert.Contains("double x", s);
        Assert.Contains("bool x", s);
        Assert.Equal(1, r.Stats.Fallback);
    }

    [Fact]
    public void Generics_stay_generic_drop_constraints_and_fill_defaults()
    {
        Map("export declare class Box<T extends object = string, U = number> { value: T; other: U; map<V>(f: (x: T) => V): Box<V, U>; static of<X>(x: X): Box<X>; } export declare function use(b: Box): Box<string, string>;", out string s);
        Assert.Contains("public partial class Box<T, U>", s);
        Assert.Contains("public T Value", s);
        Assert.Contains("public Box<V, U> Map<V>(global::System.Func<T, V> f)", s);
        Assert.Contains("Use(Box<string, double> b)", s);
        Assert.Contains("Box<X, double> Of<X>(X x)", s);
    }

    [Fact]
    public void Data_interfaces_are_records_and_interfaces_with_methods_are_proxies()
    {
        Map("export interface Opts { a?: string; b: number; nested: { c: boolean }; } export interface Svc { run(o: Opts): Opts; name: string; } export interface Sub extends Opts { d: string }", out string s);
        Assert.Contains("public partial class Opts : global::RecursiveAI.OneWebRuntime.Proxies.JsRecord", s);
        Assert.Contains("public partial class Svc : global::RecursiveAI.OneWebRuntime.Proxies.JsProxy", s);
        Assert.Contains("public partial class Sub : Opts", s);
        Assert.Contains("string? A", s);
        Assert.Contains("public partial class OptsNested : global::RecursiveAI.OneWebRuntime.Proxies.JsRecord", s);
    }

    [Fact]
    public void Merged_declarations_become_one_type()
    {
        var r = Map("export interface A { a: string } export interface A { b: number } export declare class A { c(): void }", out string s);
        Assert.Equal(1, r.Types.Count(t => t.Name == "A"));
        Assert.Contains("string A_", s); // the member `a` would collide with its type's name
        Assert.Contains("double B", s);
        Assert.Contains("void C()", s);
    }

    [Fact]
    public void Enums_map_with_conversions_and_numeric_enums_keep_their_values()
    {
        Map("export declare enum Dir { Up = 1, Down, Left = 10 } export declare enum S { A = 'a', B = 'b-c' } export declare function f(d: Dir, s: S): Dir;", out string s);
        Assert.Contains("Up = 1,", s);
        Assert.Contains("Left = 10,", s);
        Assert.Contains("DirJs", s);
        Assert.Contains("\"b-c\" => S.B", s);
        Assert.Contains("public static Dir F(Dir d, S s)", s);
    }

    [Fact]
    public void Overloads_stay_overloads_and_identical_signatures_collapse()
    {
        Map("export declare function f(a: string): string; export declare function f(a: number): number; export declare function f(a: string): void; export declare function g<T>(x: T): T; export declare function g<U>(x: U): U;", out string s);
        Assert.Contains("string F(string a)", s);
        Assert.Contains("double F(double a)", s);
        Assert.DoesNotContain("void F(string a)", s);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(s, " G<"));
    }

    [Fact]
    public void Classes_get_constructors_statics_and_a_wrapping_constructor()
    {
        Map("export declare class C { constructor(a: string, b?: number); static make(): C; static readonly VERSION: string; private hidden: number; protected prot(): void; m(): this; }", out string s);
        Assert.Contains("public C(string a, double? b = default) : base(global::RecursiveAI.OneWebRuntime.Proxies.JsBridge.Construct(\"pkg\", \"C\"", s);
        Assert.Contains("public C(global::RecursiveAI.OneWebRuntime.Proxies.JsHandle handle)", s);
        Assert.Contains("public static C Make()", s);
        Assert.Contains("public static string VERSION", s);
        Assert.DoesNotContain("Hidden", s);
        Assert.DoesNotContain("Prot()", s);
        Assert.Contains("public C M()", s);
    }

    [Fact]
    public void Accessor_pairs_become_one_property_and_getters_alone_are_read_only()
    {
        Map("export declare class Acc { get a(): string; set a(v: string); get b(): number; set c(v: boolean); readonly d: string; }", out string s);
        Assert.Contains("public string A\n    {\n        get =>", s.Replace("\r", ""));
        Assert.Contains("\"a\", value)", s);
        Assert.DoesNotContain("\"b\", value)", s);
        Assert.Contains("public bool C\n", s.Replace("\r", ""));
    }

    [Fact]
    public void Namespaces_become_nested_static_facades_and_types_inside_are_hoisted()
    {
        Map("export declare namespace util { function twice(n: number): number; const version: string; interface Cfg { on: boolean } class Tool { go(): void } }", out string s);
        Assert.Contains("public static class Util", s);
        Assert.Contains("public static double Twice(double n)", s);
        Assert.Contains("\"util.twice\"", s);
        Assert.Contains("public partial class Cfg", s);
        Assert.Contains("public partial class Tool", s);
    }

    [Fact]
    public void Utility_and_builtin_types_map_to_dotnet_types()
    {
        Map("export declare function f(a: Array<string>, b: ReadonlyArray<number>, c: Record<string, boolean>, d: Map<string, number>, e: Set<string>, f: Partial<{x: number}>, g: Uint8Array, h: Float32Array, i: Promise<string[]>, j: NonNullable<string | null>, k: [string, number], l: Awaited<Promise<number>>, m: Error): void;", out string s);
        Assert.Contains("IReadOnlyList<string> a", s);
        Assert.Contains("IReadOnlyList<double> b", s);
        Assert.Contains("IReadOnlyDictionary<string, bool> c", s);
        Assert.Contains("IReadOnlyDictionary<string, double> d", s);
        Assert.Contains("IReadOnlySet<string> e", s);
        Assert.Contains("Memory<byte> g", s);
        Assert.Contains("Memory<float> h", s);
        Assert.Contains("(string, double) k", s);
        Assert.Contains("string j", s);
        Assert.Contains("double l", s);
        Assert.Contains("global::System.Exception m", s);
    }

    [Fact]
    public void Platform_types_map_by_name_to_the_generated_web_api()
    {
        Map("export declare function f(e: HTMLElement, ev: MouseEvent, c: CustomEvent<{ a: number }>, d: CustomEvent<never>, s: AbortSignal, u: URL): Promise<Response>;", out string s);
        Assert.Contains("global::RecursiveAI.OneWebRuntime.Html.HTMLElement e", s);
        Assert.Contains("global::RecursiveAI.OneWebRuntime.Events.MouseEvent ev", s);
        Assert.Matches(@"Proxies\.CustomEvent<\w+> c\b", s);
        Assert.Contains("global::RecursiveAI.OneWebRuntime.Dom.CustomEvent d", s);
        Assert.Contains("global::RecursiveAI.OneWebRuntime.Dom.AbortSignal s", s);
        Assert.Contains("global::RecursiveAI.OneWebRuntime.Url.URL u", s);
        Assert.Contains("Task<global::RecursiveAI.OneWebRuntime.Fetch.Response>", s);
    }

    [Fact]
    public void Names_follow_dotnet_conventions_and_avoid_collisions()
    {
        Map("export declare class thing { object: string; class: number; toString(): string; equals(o: any): boolean; static name: string; 'aria-label': string; item: string; [k: string]: any; thing: number; } export declare function fn(object: string, params: number, event: boolean): void;", out string s);
        Assert.Contains("class Thing", s);
        Assert.Contains("public string Object", s);
        Assert.Contains("public double Class", s);
        Assert.Contains("public new string ToString()", s);
        Assert.Contains("Equals_", s);
        Assert.Contains("AriaLabel", s);
        Assert.Contains("Thing_", s);
        Assert.Contains("Fn(string @object, double @params, bool @event)", s);
    }

    [Fact]
    public void Anything_that_cannot_be_typed_falls_back_to_JsValue_and_is_counted_and_named()
    {
        var r = Map("export type Cond<T> = T extends (infer U)[] ? U : T; export declare function a(x: any, y: unknown): object; export declare function b<T>(x: Cond<T>): void; export declare function c(x: Missing): void; export declare function ok(x: string): string;", out string s);
        Assert.Contains("global::RecursiveAI.OneEcma.JsValue A(global::RecursiveAI.OneEcma.JsValue x, global::RecursiveAI.OneEcma.JsValue y)", s);
        Assert.Equal(1, r.Stats.Typed);
        Assert.Equal(3, r.Stats.Fallback);
        Assert.Contains(r.Diagnostics, d => d.Id == "OWR003" && d.Message.Contains("conditional type"));
        Assert.Contains(r.Diagnostics, d => d.Id == "OWR003" && d.Message.Contains("unresolved type 'Missing'"));
    }

    [Fact]
    public void Skipped_declarations_are_named_with_their_reason()
    {
        var r = Map("export declare class C { [Symbol.iterator](): Iterator<string>; ok: number; }", out _);
        Assert.Contains(r.Diagnostics, d => d.Id == "OWR004" && d.Message.Contains("[Symbol.iterator]") && d.Message.Contains("symbol-keyed"));
        Assert.Equal(1, r.Stats.Skipped);
    }

    [Fact]
    public void Mapped_types_map_to_their_source_or_a_dictionary()
    {
        Map("export interface P { a: number } export declare function f(x: { [K in keyof P]?: P[K] }, y: { [K in 'a' | 'b']: number }, z: { [k: string]: P }): void;", out string s);
        Assert.Contains("P x", s);
        Assert.Contains("IReadOnlyDictionary<string, double> y", s);
        Assert.Contains("IReadOnlyDictionary<string, P> z", s);
    }

    [Fact]
    public void Type_aliases_expand_and_recursive_aliases_terminate()
    {
        Map("export type Id = string | number; export type Json = string | number | Json[] | { [k: string]: Json }; export type Pair<A, B = A> = [A, B]; export declare function f(i: Id, j: Json, p: Pair<string>): void;", out string s);
        Assert.Contains("Union<string, double> i", s);
        Assert.Contains("(string, string) p", s);
    }

    [Fact]
    public void Global_tag_name_maps_make_elements_and_a_package_without_a_manifest_still_gets_events_slots_and_parts_from_docs()
    {
        var p = new TestPackage()
            .Package("el", "/** An element.\n * @event el-go - Fired on go.\n * @slot - Content.\n * @csspart box - The box. */\nexport declare class MyEl extends HTMLElement { count: number; go(): void; title: string; }\ndeclare global { interface HTMLElementTagNameMap { 'my-el': MyEl } interface HTMLElementEventMap { 'el-go': CustomEvent<{ n: number }> } }");
        var r = p.Generate("el", out string s);
        Assert.Contains("JsElement(\"my-el\"", s);
        Assert.Contains("public partial class MyEl : global::RecursiveAI.OneWebRuntime.Html.HTMLElement", s);
        Assert.Matches(@"event global::System\.EventHandler<global::RecursiveAI\.OneWebRuntime\.Proxies\.CustomEvent<\w+>>\? ElGo", s);
        Assert.Contains("public const string Box = \"box\"", s);
        Assert.Equal(1, r.Stats.Elements);
    }

    [Fact]
    public void Elements_carry_script_names_named_slots_and_a_text_property_setter()
    {
        var p = new TestPackage()
            .Package("el2", "/** An element.\n * @event el-go - Fired on go.\n * @slot - Content.\n * @slot header - The header. */\nexport declare class MyEl2 extends HTMLElement { maxItems: number; label: string; open: boolean; go(): void; }\ndeclare global { interface HTMLElementTagNameMap { 'my-el2': MyEl2 } interface HTMLElementEventMap { 'el-go': CustomEvent<{ n: number }> } }");
        p.Generate("el2", out string s);
        Assert.Contains("[global::RecursiveAI.OneWebRuntime.Proxies.JsSlot(\"header\")]", s);
        Assert.DoesNotContain("JsSlot(\"\")", s);
        Assert.Contains("[global::RecursiveAI.OneWebRuntime.Proxies.JsName(\"maxItems\")]", s);
        Assert.Contains("[global::RecursiveAI.OneWebRuntime.Proxies.JsName(\"go\")]", s);
        Assert.Contains("[global::RecursiveAI.OneWebRuntime.Proxies.JsName(\"el-go\")]", s);
        Assert.Contains("IJsTextProperties", s);
        Assert.Contains("case \"maxItems\":", s);
        Assert.Contains("case \"open\":", s);
    }

    [Fact]
    public void A_manifest_only_element_is_built_from_the_manifest_and_reported()
    {
        var p = new TestPackage().Package("mo", "export {};", "{\"schemaVersion\":\"1.0.0\",\"modules\":[{\"path\":\"x.js\",\"declarations\":[{\"kind\":\"class\",\"name\":\"Gone\",\"tagName\":\"x-gone\",\"customElement\":true,\"members\":[{\"kind\":\"field\",\"name\":\"n\",\"type\":{\"text\":\"number\"}}],\"events\":[{\"name\":\"x-ev\"}]}]}]}");
        var r = p.Generate("mo", out string s);
        Assert.Contains("class Gone : global::RecursiveAI.OneWebRuntime.Html.HTMLElement", s);
        Assert.Contains("public double N", s);
        Assert.Contains("XEv", s);
        Assert.Contains(r.Diagnostics, d => d.Id == "OWR008");
    }

    [Fact]
    public void Output_is_deterministic()
    {
        var a = new TestPackage().Package("d", "export declare class A { x: 'a' | 'b'; f<T>(t: T): T } export declare function g(a: A): void; export type T = 'q' | 'r';");
        a.Generate("d", out string s1);
        a.Generate("d", out string s2);
        Assert.Equal(s1, s2);
    }

    [Fact]
    public void An_intersection_of_object_types_is_one_type_with_the_members_of_every_part()
    {
        var r = Map("export interface A { a: number } export interface B { b: string; go(): void } export declare function f(x: A & B & { c: boolean }): void; export declare const k: A & { extra?: string };", out string s);
        Assert.Contains("public double A", s);
        Assert.Contains("public string B", s);
        Assert.Contains("public bool C", s);
        Assert.Contains("string? Extra", s);
        Assert.Equal(0, r.Stats.Fallback);
    }

    [Fact]
    public void An_intersection_with_a_primitive_or_an_unresolved_part_stays_JsValue()
    {
        var r = Map("export interface A { a: number } export declare function f(x: A & string): void; export declare function g(x: A & Missing): void;", out string s);
        Assert.Contains("JsValue x", s);
        Assert.True(r.Stats.Fallback >= 2);
    }

    [Fact]
    public void A_default_type_argument_that_indexes_another_parameter_does_not_leave_the_parameter_unresolved()
    {
        var r = Map("export interface Base { _def: { name: string } } export interface Ctor<T extends Base, D = T['_def']> { new (def: D): T; init(inst: T, def: D): void; } export declare function make<T extends Base, D = T['_def']>(name: string, init: (inst: T, def: D) => void): Ctor<T, D>;", out string s);
        Assert.DoesNotContain("unresolved type 'D'", string.Join("\n", r.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public void Conditional_types_with_a_never_branch_or_two_equal_branches_map_to_the_other_branch()
    {
        var r = Map("export declare function a<T>(x: T extends string ? number : never): void; export declare function b<T>(x: T extends string ? number : number): void; export declare function c<T>(x: T extends string ? number : boolean): void;", out string s);
        Assert.Contains("double x", s);
        Assert.Contains("Union<double, bool> x", s);
        Assert.Equal(0, r.Stats.Fallback);
    }

    [Fact]
    public void ReturnType_Extract_and_TemplateStringsArray_are_typed()
    {
        var r = Map("export declare function f(): string; export declare function g(x: ReturnType<typeof f>, y: Extract<string | number, string>, z: TemplateStringsArray): void;", out string s);
        Assert.Contains("string x", s);
        Assert.Contains("string y", s);
        Assert.Contains("IReadOnlyList<string> z", s);
        Assert.Equal(0, r.Stats.Fallback);
    }

    [Fact]
    public void A_namespace_with_some_export_modifiers_exports_all_its_declarations_and_the_export_equals_target_is_the_module()
    {
        // @types/react writes "export function" for some members of its namespace and a plain "function" for the rest; both are exported.
        Map("declare namespace R { export function a(): string; function b(x: number): number; } export = R;", out string s);
        Assert.Contains("string A()", s);
        Assert.Contains("double B(double x)", s);
    }

    [Fact]
    public void An_indexed_access_over_an_empty_interface_is_never_and_a_recursive_alias_is_a_script_value()
    {
        Map("interface Extra {} export type Node = string | number | Iterable<Node> | Extra[keyof Extra]; export declare function render(n: Node): void; export type Box = string | Extra[keyof Extra]; export declare function box(b: Box): void;", out string s);
        Assert.Contains("void Render(global::RecursiveAI.OneEcma.JsValue n)", s);
        Assert.Contains("void Box(string b)", s);
    }

    [Fact]
    public void An_intersection_of_attributes_and_a_type_parameter_is_the_type_parameter()
    {
        Map("export interface Attributes { key?: string; } export declare function create<P extends {}>(type: string, props?: Attributes & P | null): P;", out string s);
        Assert.Contains("P Create<P>(string type, P? props = default)", s);
    }

    [Fact]
    public void Delegate_arguments_and_properties_are_wrapped_for_script_and_results_of_generated_classes_register_themselves()
    {
        Map("export interface Opts { onDone?: (n: number) => void; } export declare class Made { value: string; } export declare function use(cb: (n: number) => string, o?: Opts): Made;", out string s);
        Assert.Contains("ProxyCallback.From(cb)", s);
        Assert.Contains("ProxyCallback.From(value)", s);
        Assert.Contains("InvokeExportR<Made>(", s);
        Assert.Contains("IJsRegistered<Made>.RegisterSelf()", s);
    }

    [Fact]
    public void Packages_that_share_a_namespace_write_each_type_once()
    {
        var p = new TestPackage()
            .Package("lib", "export interface Shared { a: string; } export declare function make(): Shared;")
            .Package("app", "import { Shared } from 'lib'; export declare function use(s: Shared): void;");
        var emitted = new RecursiveAI.OneWebRuntime.Generators.Mapping.SharedTypeNames();
        PackageRequest Req(string n) { var r = p.Request(n); r.Namespace = "T.Both"; return r; }
        ProxyBuilder.Build(p.Files, Req("app"), out string first, out _, null, emitted);
        ProxyBuilder.Build(p.Files, Req("lib"), out string second, out _, null, emitted);
        Assert.Contains("class Shared", first);
        Assert.DoesNotContain("class Shared", second);
        Assert.Contains("Shared Make()", second);
    }

    [Fact]
    public void Packages_that_share_a_namespace_keep_one_name_per_declaration_when_two_declarations_read_alike()
    {
        // `_Thing` and `Thing` both read as `Thing` in C#. The package that meets them in a different order must not swap them.
        var p = new TestPackage()
            .Package("lib", "export interface Thing<A = unknown> { a: A; } export interface _Thing<B = string> extends Thing<B> { b: B; } export declare function make(): _Thing<string>;")
            .Package("app", "import { Thing } from 'lib'; export declare function use(t: Thing<number>): void;");
        var shared = new RecursiveAI.OneWebRuntime.Generators.Mapping.SharedTypeNames();
        PackageRequest Req(string n) { var r = p.Request(n); r.Namespace = "T.Both"; return r; }
        ProxyBuilder.Build(p.Files, Req("app"), out string first, out _, null, shared);
        ProxyBuilder.Build(p.Files, Req("lib"), out string second, out _, null, shared);
        Assert.Contains("class Thing<AArg>", first);
        Assert.DoesNotContain("class Thing<AArg>", second);
        Assert.Contains("class Thing2<BArg> : Thing<BArg>", second);
        Assert.Contains("Thing2<string> Make()", second);
    }

    [Fact]
    public void A_constructor_signature_type_parameter_stands_for_the_class_parameter_and_a_derived_indexer_hides_the_inherited_one()
    {
        Map("export interface Envelope<T = unknown> { value: T; } export declare const Envelope: { new <T>(label: string, value: T): Envelope<T>; };", out string s);
        Assert.Contains("public Envelope(string label, T value)", s);
        Map("export interface Base { [key: string]: string; } export interface Derived extends Base { [key: string]: string; extra: string; }", out s);
        Assert.Contains("public new string? this[string key]", s);
    }

    [Fact]
    public void An_element_type_that_holds_an_array_of_itself_through_an_interface_is_a_script_value()
    {
        // The shape JSX element types have: the alias is a union with an interface that extends Array of the alias.
        var r = Map("export type Element = Leaf | ArrayElement | string | number | null | undefined; export interface ArrayElement extends Array<Element> {} export interface Leaf { n: number; } export declare function mount(code: () => Element): () => void;", out string s);
        Assert.Contains("Mount(global::System.Func<global::RecursiveAI.OneEcma.JsValue> code)", s);
    }

    [Fact]
    public void Results_that_are_delegates_or_tuples_register_their_conversions_before_the_proxy_host_converts_them()
    {
        Map("export interface Setter<T> { (value: T): T; } export declare function createSignal<T>(value: T): [get: () => T, set: Setter<T>]; export declare function stopper(): () => void; export declare function maker(): () => number;", out string s);
        Assert.Contains("JsConversions.Func<T>();", s);
        Assert.Contains("JsConversions.Class<Setter<T>>();", s);
        Assert.Contains("JsConversions.Tuple<global::System.Func<T>, Setter<T>>();", s);
        Assert.Contains("JsConversions.Action();", s);
        Assert.Contains("JsConversions.Func<double>();", s);
    }

    [Fact]
    public void A_package_without_a_root_declaration_gets_its_elements_from_the_manifest_modules()
    {
        var p = new TestPackage()
            .Add("nr/package.json", "{\"name\":\"nr\",\"version\":\"1.0.0\"}")
            .Add("nr/button/btn.d.ts", "export declare class MdBtn extends HTMLElement { label: string; focus(options?: FocusOptions & { trailing?: boolean }): void; } declare global { interface HTMLElementTagNameMap { 'md-btn': MdBtn } }")
            .Add("nr/custom-elements.json", "{\"schemaVersion\":\"1.0.0\",\"modules\":[{\"kind\":\"javascript-module\",\"path\":\"button/btn.js\",\"declarations\":[{\"kind\":\"class\",\"name\":\"MdBtn\",\"tagName\":\"md-btn\",\"customElement\":true}]}]}");
        var result = p.Generate("nr", out string source);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "OWR007");
        Assert.Contains("class MdBtn", source);
        Assert.Contains("\"md-btn\"", source);
        Assert.Contains("Label", source);
    }

    [Fact]
    public void An_element_method_that_only_overloads_an_ancestors_method_has_no_hiding_modifier()
    {
        // Without the check the second focus() is generated `new` and the compiler warns that it hides nothing.
        Map("export declare class A extends HTMLElement { focus(options?: FocusOptions): void; } export declare class B extends A { focus(options?: FocusOptions & { trailing?: boolean }): void; } declare global { interface HTMLElementTagNameMap { 'x-a': A; 'x-b': B } }", out string s);
        Assert.Contains("new void Focus(global::RecursiveAI.OneWebRuntime.Html.FocusOptions? options = default)", s);
        Assert.DoesNotContain("new void Focus(global::RecursiveAI.OneEcma.JsValue", s);
    }

    [Fact]
    public void A_base_that_is_a_constant_typed_as_mixin_applications_contributes_its_class_and_instance_members()
    {
        Map("export type Ctor<I = object> = abstract new (...args: any[]) => I; export type Mixed<B, I = object> = (abstract new (...args: any[]) => I) & B; export interface Validation { readonly valid: boolean; reportValidity(): boolean; } export interface Named { name: string; } export declare class Base extends HTMLElement { baseValue: number; } declare const withNamed: Mixed<typeof Base, Named>; declare const both: Mixed<typeof withNamed, Validation>; export declare class Field extends both { text: string; } declare global { interface HTMLElementTagNameMap { 'x-field': Field } }", out string s);
        Assert.Contains("class Field : Base", s);
        Assert.Contains("public bool ReportValidity()", s);
        Assert.Contains("public bool Valid", s);
        Assert.Contains("public string Name", s);
    }
}
