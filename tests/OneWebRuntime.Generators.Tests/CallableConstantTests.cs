using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>A constant whose type is a function type is a function of the module: it becomes static methods, because a script function cannot be read as a delegate.</summary>
public sealed class CallableConstantTests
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
    public void A_constant_of_a_generic_function_alias_becomes_a_method_with_the_alias_arguments_bound()
    {
        string s = Generate("export interface App<H> { mount(root: H | string): void; } export type CreateApp<H> = (component: object, props?: Record<string, unknown> | null) => App<H>; export declare const createApp: CreateApp<string>;");
        Assert.Contains("public static App<string> CreateApp(", s);
        Assert.Contains("component", s);
        Assert.Contains("InvokeExport", s);
        Assert.DoesNotContain("System.Func<", s);
    }

    [Fact]
    public void A_constant_of_an_interface_with_only_call_signatures_gets_one_method_per_signature()
    {
        string s = Generate("export interface Pick { (a: string): string; (a: number, b?: number): number; } export declare const pick: Pick;");
        Assert.Contains("public static string Pick(string a)", s);
        Assert.Contains("public static double Pick(double a, double? b = default)", s);
    }

    [Fact]
    public void A_constant_of_a_function_type_literal_becomes_a_method()
    {
        string s = Generate("export declare const twice: (x: number) => number;");
        Assert.Contains("public static double Twice(double x)", s);
    }
}
