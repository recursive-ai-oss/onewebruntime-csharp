using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>The rules that d3's declarations (generic selections, scales with defaulted type parameters, listeners keyed by event name) need.</summary>
public sealed class D3ShapeTests
{
    private static string Generate(string dts)
    {
        var p = new TestPackage().Package("pkg", dts, null);
        p.Generate("pkg", out string source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        return source;
    }

    [Fact]
    public void A_type_parameter_constrained_to_string_is_a_string()
    {
        string s = Generate("export declare class Sel { on<Source extends string>(typenames: Source, listener: (this: Element, event: any, d: number) => void): this; }");
        Assert.Contains("On(string typenames, global::System.Action<global::RecursiveAI.OneWebRuntime.Dom.Event, double> listener)", s);
        Assert.DoesNotContain("On<Source>", s);
    }

    [Fact]
    public void A_type_parameter_defaulting_to_never_is_not_a_csharp_type_parameter()
    {
        string s = Generate("export declare class Scale<R, O, U = never> { (v: number): O | U; range(r: R[]): this; } export declare function scale<R = number, O = R, U = never>(): Scale<R, O, U>;");
        Assert.Contains("class Scale<R, O>", s);
        Assert.DoesNotContain("Scale<R, O, U>", s);
    }

    [Fact]
    public void A_union_parameter_with_a_callback_also_takes_the_callback_alone()
    {
        string s = Generate("export declare class Sel { attr(name: string, value: string | number | ((d: number, i: number) => string | number)): this; }");
        Assert.Contains("Attr(string name, global::System.Func<double, double, global::RecursiveAI.OneWebRuntime.Union<string, double>> value)", s);
        Assert.Contains("Attr(string name, global::RecursiveAI.OneWebRuntime.Union<string, double, global::System.Func<", s);
    }
    [Fact]
    public void A_callback_parameter_typed_as_an_array_like_is_a_list()
    {
        string s = Generate("export declare class Sel { each(f: (this: Element, d: number, i: number, nodes: ArrayLike<Element>) => void): this; }");
        Assert.Contains("IReadOnlyList<global::RecursiveAI.OneWebRuntime.Dom.Element>", s);
        Assert.DoesNotContain("ArrayLike", s);
    }

    [Fact]
    public void A_callback_parameter_named_event_without_a_type_is_the_platform_event()
    {
        string s = Generate("export declare class Sel { on(name: string, listener: (event: any) => void): this; }");
        Assert.Contains("global::System.Action<global::RecursiveAI.OneWebRuntime.Dom.Event> listener", s);
    }

    [Fact]
    public void An_optional_union_parameter_gets_no_delegate_only_overload_so_a_call_without_it_is_not_ambiguous()
    {
        string s = Generate("export declare class Chart { update(mode?: string | ((m: number) => string)): void; }");
        Assert.DoesNotContain("Update(global::System.Func<", s);
        Assert.Contains("Update(global::RecursiveAI.OneWebRuntime.Union<string, global::System.Func<", s);
    }
}
