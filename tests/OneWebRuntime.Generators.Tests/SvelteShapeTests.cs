using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Declaration shapes a component library writes with conditional types and generic records, and how they map.</summary>
public sealed class SvelteShapeTests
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
    public void A_conditional_type_inside_an_intersection_contributes_the_members_of_its_branches()
    {
        string s = Generate("export type Options<P> = { target: string; } & (P extends undefined ? { props?: P } : { props: P; anchor?: string });" +
            " export declare function mount<P>(options: Options<P>): void;");
        Assert.Contains("Target", s);
        Assert.Contains("Props", s);
        Assert.Contains("Anchor", s);
    }

    [Fact]
    public void A_constructor_type_in_a_union_is_left_out_when_another_member_remains()
    {
        string s = Generate("export interface Comp { (x: string): void; } export declare function mount(component: (new (x: string) => object) | Comp): void;");
        Assert.DoesNotContain("JsValue component", s);
    }

    [Fact]
    public void A_record_parameter_accepts_a_script_object_as_well_as_a_typed_record()
    {
        string s = Generate("export declare function mount(options: Record<string, any>): void;");
        Assert.Contains("JsValue", s);
    }
}
