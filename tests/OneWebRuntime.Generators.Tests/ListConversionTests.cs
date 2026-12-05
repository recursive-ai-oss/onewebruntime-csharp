using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>A result that is an array of the package's own interfaces registers the list conversion the proxy host needs before it converts the result.</summary>
public sealed class ListConversionTests
{
    [Fact]
    public void A_property_and_a_method_result_that_are_arrays_of_an_interface_register_the_list_of_that_class()
    {
        var p = new TestPackage().Package("pkg", "export interface Item { name: string; } export interface Box { readonly items: Item[]; find(): Item[]; } export declare const box: Box;", null);
        p.Generate("pkg", out string source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        Assert.Contains("JsConversions.List<Item>()", source);
    }

    [Fact]
    public void A_record_result_registers_the_dictionary_conversion_for_its_value_type()
    {
        var p = new TestPackage().Package("pkg", "export interface Match { params: Record<string, string | undefined>; } export declare const match: Match;", null);
        p.Generate("pkg", out string source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        Assert.Contains("JsConversions.Dictionary<string?>()", source);
    }
}
