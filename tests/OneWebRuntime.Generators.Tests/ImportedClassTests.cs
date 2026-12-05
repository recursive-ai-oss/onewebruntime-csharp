using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>Classes that a package only reaches through an import, abstract classes that script hands instances of, and callbacks that take a class.</summary>
public sealed class ImportedClassTests
{
    private static string Generate(TestPackage p, string name)
    {
        p.Generate(name, out string source);
        var diags = Compilation.Compile(new[] { source }, out _);
        Assert.True(diags.Count == 0, string.Join("\n", diags.Take(5).Select(d => d.ToString())) + "\n" + source);
        return source;
    }

    [Fact]
    public void A_class_imported_from_another_package_calls_its_statics_and_constructor_through_that_package()
    {
        var p = new TestPackage()
            .Package("core", "export declare class Doc { static of(text: string): Doc; constructor(text: string); readonly length: number; }")
            .Package("ui", "import { Doc } from \"core\"; export declare function open(): Doc;");
        string source = Generate(p, "ui");
        Assert.Contains("InvokeStaticR<Doc>(\"core\", \"Doc\", \"of\"", source);
        Assert.Contains("JsBridge.Construct(\"core\", \"Doc\"", source);
    }

    [Fact]
    public void An_abstract_class_is_a_proxy_that_can_wrap_the_instances_script_returns()
    {
        var p = new TestPackage().Package("pkg", "export declare abstract class Text { readonly length: number; slice(from: number): string; } export declare function current(): Text;");
        string source = Generate(p, "pkg");
        Assert.DoesNotContain("abstract partial class Text", source);
        Assert.Contains("IJsRegistered<Text>", source);
        Assert.Contains("JsBridge.InvokeExportR<Text>(", source);
    }

    [Fact]
    public void A_callback_that_takes_a_class_registers_the_class_before_script_calls_it()
    {
        var p = new TestPackage().Package("pkg", "export interface Update { readonly changed: boolean; } export declare function listen(callback: (update: Update) => void): void;");
        string source = Generate(p, "pkg");
        Assert.Contains("JsConversions.Class<Update>();", source);
        Assert.Contains("JsConversions.Action<Update>();", source);
    }

    [Fact]
    public void A_type_parameter_named_like_a_class_is_not_taken_for_the_class()
    {
        var p = new TestPackage().Package("pkg", "export interface Input { x: number; } export declare class Facet<Input> { of(value: Input): string; } export declare const facet: Facet<(u: number) => void>;");
        Generate(p, "pkg");
    }
}
