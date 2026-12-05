using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

/// <summary>
/// The proxies the generator emitted into the sample project (Shoelace's sl-button from its published declarations and manifest, and a
/// Lit-style counter), checked by their public surface. The sample compiles with warnings as errors, so this also proves the output builds.
/// </summary>
public sealed class SampleSurfaceTests
{
    private static readonly string[] s_expected1 = { "Default", "Prefix", "Suffix" };
    private static readonly string[] s_expected2 = { "Base", "Prefix", "Label", "Suffix", "Caret", "Spinner" };
    private static readonly string[] s_expected3 = { "Default", "Primary", "Success", "Neutral", "Warning", "Danger", "Text" };
    private static readonly string[] s_expected4 = { "Small", "Medium", "Large" };
    private static readonly string[] s_expected5 = { "Button", "Submit", "Reset" };
    private static readonly string[] s_expected6 = { "SlBlur", "SlFocus", "SlInvalid" };
    private static readonly string[] s_expected7 = { "Default", "Icon" };
    private static readonly string[] s_expected8 = { "label", "options" };

    private static readonly Type SlButton = Type.GetType("Sample.Shoelace.SlButton, OneWebRuntime.Generators.Sample", true)!;
    private static readonly Type Counter = Type.GetType("Sample.Counter.OwrCounter, OneWebRuntime.Generators.Sample", true)!;
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static string Describe(PropertyInfo p) => p.PropertyType.Name.Replace("`1", "") + " " + p.Name + (p.CanWrite ? " {get;set;}" : " {get;}");

    [Fact]
    public void SlButton_is_a_typed_element_derived_from_the_shoelace_base_with_its_tag_slots_and_parts()
    {
        Assert.Equal("ShoelaceElement", SlButton.BaseType!.Name);
        Assert.Equal("LitElement", SlButton.BaseType.BaseType!.Name);
        var attr = SlButton.GetCustomAttributesData().Single(a => a.AttributeType.Name == "JsElementAttribute");
        Assert.Equal("sl-button", attr.ConstructorArguments[0].Value);
        Assert.Equal("@shoelace-style/shoelace", attr.NamedArguments.Single(n => n.MemberName == "Module").TypedValue.Value);
        Assert.Equal("sl-button", SlButton.GetField("Tag")!.GetRawConstantValue());
        var slots = SlButton.GetNestedType("Slots")!.GetFields().ToDictionary(f => f.Name, f => (string)f.GetRawConstantValue()!);
        Assert.Equal(s_expected1, slots.Keys);
        Assert.Equal("", slots["Default"]);
        Assert.Equal(s_expected2, SlButton.GetNestedType("Parts")!.GetFields().Select(f => f.Name));
    }

    [Fact]
    public void SlButton_properties_have_the_declared_types_and_string_unions_are_enums()
    {
        var props = SlButton.GetProperties(Declared).ToDictionary(p => p.Name, Describe);
        Assert.Equal("Boolean Disabled {get;set;}", props["Disabled"]);
        Assert.Equal("Boolean Loading {get;set;}", props["Loading"]);
        Assert.Equal("String Href {get;set;}", props["Href"]);
        Assert.Equal("String Title {get;set;}", props["Title"]);
        Assert.Equal("String FormAction {get;set;}", props["FormAction"]);
        Assert.Equal("Boolean Invalid {get;set;}", props["Invalid"]);
        Assert.Equal("Union`2 Button {get;set;}", props["Button"]);
        var variant = SlButton.GetProperty("Variant")!.PropertyType;
        Assert.True(variant.IsEnum);
        Assert.Equal(s_expected3, Enum.GetNames(variant));
        Assert.Equal(s_expected4, Enum.GetNames(SlButton.GetProperty("Size")!.PropertyType));
        Assert.Equal(s_expected5, Enum.GetNames(SlButton.GetProperty("Type")!.PropertyType));
        // The enum converts to and from the JavaScript strings.
        var js = variant.Assembly.GetType(variant.FullName + "Js")!;
        Assert.Equal("primary", js.GetMethod("ToJs")!.Invoke(null, new[] { Enum.Parse(variant, "Primary") }));
        Assert.Equal(Enum.Parse(variant, "Danger"), js.GetMethod("FromJs")!.Invoke(null, new object?[] { "danger" }));
        Assert.Null(js.GetMethod("FromJs")!.Invoke(null, new object?[] { "nope" }));
        // A text form (markup, hosts that only have strings) is a script value or a member name in any case.
        Assert.Equal(Enum.Parse(variant, "Danger"), js.GetMethod("FromText")!.Invoke(null, new object?[] { "danger" }));
        Assert.Equal(Enum.Parse(variant, "Danger"), js.GetMethod("FromText")!.Invoke(null, new object?[] { "Danger" }));
        Assert.Null(js.GetMethod("FromText")!.Invoke(null, new object?[] { "nope" }));
    }

    [Fact]
    public void SlButton_methods_and_events_are_typed_and_the_platform_names_it_hides_use_new()
    {
        var methods = SlButton.GetMethods(Declared).Where(m => !m.IsSpecialName).Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal);
        Assert.Subset(methods.ToHashSet(), new System.Collections.Generic.HashSet<string> { "Blur", "CheckValidity", "Click", "Focus", "GetForm", "ReportValidity", "SetCustomValidity" });
        Assert.Equal(typeof(void), SlButton.GetMethod("SetCustomValidity")!.ReturnType);
        Assert.Equal(typeof(string), SlButton.GetMethod("SetCustomValidity")!.GetParameters().Single().ParameterType);
        Assert.Equal(typeof(bool), SlButton.GetMethod("CheckValidity")!.ReturnType);
        var focus = SlButton.GetMethod("Focus", Declared)!.GetParameters().Single();
        Assert.Equal("FocusOptions", focus.ParameterType.Name);
        Assert.True(focus.IsOptional);
        Assert.Equal("HTMLFormElement", SlButton.GetMethod("GetForm")!.ReturnType.Name);
        var events = SlButton.GetEvents(Declared).ToDictionary(e => e.Name, e => e.EventHandlerType!.GetGenericArguments().Single().Name);
        Assert.Equal(s_expected6, events.Keys.OrderBy(k => k, StringComparer.Ordinal));
        Assert.Equal("CustomEvent", events["SlBlur"]);
    }

    [Fact]
    public void SlButton_leaves_out_what_is_not_public_instance_api()
    {
        var names = SlButton.GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => m.Name).ToHashSet();
        Assert.DoesNotContain("Dependencies", names);
        Assert.DoesNotContain("Styles", names);
        Assert.DoesNotContain("FormControlController", names);
        Assert.DoesNotContain("HandleClick", names);
    }

    [Fact]
    public void The_lit_style_counter_maps_properties_methods_promises_unions_records_and_events()
    {
        Assert.Equal("LitElement", Counter.BaseType!.Name);
        var props = Counter.GetProperties(Declared).ToDictionary(p => p.Name, Describe);
        Assert.Equal("Double Count {get;set;}", props["Count"]);
        Assert.Equal("String Label {get;set;}", props["Label"]);
        Assert.Equal("Nullable Max {get;set;}", props["Max"]);
        Assert.Equal("Boolean IsAtMax {get;}", props["IsAtMax"]);
        Assert.True(Counter.GetProperty("Theme")!.PropertyType.IsEnum);
        Assert.DoesNotContain("InternalState", props.Keys);

        var inc = Counter.GetMethod("Increment")!;
        Assert.Equal(typeof(double), inc.ReturnType);
        Assert.Equal(typeof(double?), inc.GetParameters().Single().ParameterType);
        Assert.Equal(typeof(System.Threading.Tasks.Task), Counter.GetMethod("Reset")!.ReturnType);
        var format = Counter.GetMethod("Format")!;
        Assert.Equal("Union`2", format.GetParameters()[0].ParameterType.Name);
        Assert.Equal(typeof(string), format.ReturnType);
        Assert.Equal("Action", Counter.GetMethod("On")!.ReturnType.Name);
        var configure = Counter.GetMethod("Configure")!.GetParameters().Single().ParameterType;
        Assert.Equal("CounterOptions", configure.Name);
        Assert.Equal("JsRecord", configure.BaseType!.Name);
        Assert.Equal(typeof(double?), configure.GetProperty("Step")!.PropertyType);
        Assert.Equal(typeof(System.Collections.Generic.IReadOnlyList<string>), configure.GetProperty("Labels")!.PropertyType);

        var ev = Counter.GetEvent("CounterChange")!;
        Assert.Equal("CustomEvent`1", ev.EventHandlerType!.GetGenericArguments()[0].Name);
        Assert.Equal("CounterChangeDetail", ev.EventHandlerType.GetGenericArguments()[0].GetGenericArguments()[0].Name);
        Assert.Equal(s_expected7, Counter.GetNestedType("Slots")!.GetFields().Select(f => f.Name));
        Assert.Equal("--counter-color", Counter.GetNestedType("CssProperties")!.GetField("CounterColor")!.GetRawConstantValue());
    }

    [Fact]
    public void The_module_facade_holds_the_exported_function()
    {
        var facade = Type.GetType("Sample.Counter.OwrSampleCounter, OneWebRuntime.Generators.Sample", true)!;
        Assert.True(facade.IsAbstract && facade.IsSealed);
        var create = facade.GetMethod("CreateCounter")!;
        Assert.Equal(Counter, create.ReturnType);
        Assert.Equal(s_expected8, create.GetParameters().Select(p => p.Name));
        Assert.True(create.GetParameters()[1].IsOptional);
    }
}
