using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Names the declarations reuse for different things (a type parameter and an interface, a function and its namespace) compile after a deterministic rename.</summary>
public sealed class NameCollisionTests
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
    public void A_function_type_parameter_named_like_an_interface_is_renamed_and_the_result_is_the_parameter()
    {
        string s = Generate("export interface Context { name: string; } export declare function useContext<Context>(): Context;");
        Assert.Contains("UseContext<ContextArg>()", s);
        Assert.DoesNotContain("InvokeExportR<ContextArg>", s);
    }

    [Fact]
    public void A_function_and_a_namespace_with_the_same_export_name_compile_and_the_collision_is_information()
    {
        string s = Generate("export declare function restore(): void; export declare namespace restore { function x(): void; }");
        Assert.Contains("RestoreMembers", s);
    }
}
