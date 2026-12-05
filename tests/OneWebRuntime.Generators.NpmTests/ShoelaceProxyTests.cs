using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.NpmTests;

/// <summary>
/// The proxies generated from the real Shoelace package, resolved from the npm registry by the build step: this project only compiles when
/// the build step's items reach the generator and the output builds with warnings as errors.
/// </summary>
public sealed class ShoelaceProxyTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    private static readonly string[] s_slots = { "Default", "Prefix", "Suffix" };
    private static readonly Type SlButton = Type.GetType("Npm.Shoelace.SlButton, OneWebRuntime.Generators.NpmTests", true)!;

    [Fact]
    public void SlButton_exists_with_its_tag_base_class_slots_and_parts()
    {
        Assert.Equal("ShoelaceElement", SlButton.BaseType!.Name);
        Assert.Equal("sl-button", SlButton.GetField("Tag")!.GetRawConstantValue());
        var attr = SlButton.GetCustomAttributesData().Single(a => a.AttributeType.Name == "JsElementAttribute");
        Assert.Equal("sl-button", attr.ConstructorArguments[0].Value);
        Assert.Equal(s_slots, SlButton.GetNestedType("Slots")!.GetFields().Select(f => f.Name));
        Assert.Contains("Base", SlButton.GetNestedType("Parts")!.GetFields().Select(f => f.Name));
    }

    [Fact]
    public void SlButton_properties_methods_and_events_are_typed()
    {
        var props = SlButton.GetProperties(Declared).ToDictionary(p => p.Name, p => p.PropertyType);
        Assert.Equal(typeof(bool), props["Disabled"]);
        Assert.Equal(typeof(bool), props["Loading"]);
        Assert.Equal(typeof(string), props["Href"]);
        Assert.True(props["Variant"].IsEnum);
        Assert.Contains("Primary", Enum.GetNames(props["Variant"]));
        Assert.True(props["Size"].IsEnum);
        Assert.Equal(typeof(bool), SlButton.GetMethod("CheckValidity")!.ReturnType);
        Assert.Equal(typeof(void), SlButton.GetMethod("SetCustomValidity")!.ReturnType);
        var events = SlButton.GetEvents(Declared).Select(e => e.Name).ToHashSet();
        Assert.Contains("SlBlur", events);
        Assert.Contains("SlFocus", events);
        Assert.Contains("SlInvalid", events);
    }
}
