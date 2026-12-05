using System.Linq;
using RecursiveAI.OneWebRuntime.Generators.Json;
using RecursiveAI.OneWebRuntime.Generators.Manifest;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Generators.Tests;

public sealed class ManifestTests
{
    private static readonly string[] s_expected1 = { "MyEl", "Late" };
    private static readonly string[] s_expected2 = { "open", "_x", "go", "stat" };
    private static readonly string[] s_expected3 = { "", "footer" };
    private static readonly string[] s_expected4 = { "b", "a", "c" };

    private const string Sample = @"{
  ""schemaVersion"": ""1.0.0"",
  ""modules"": [
    { ""kind"": ""javascript-module"", ""path"": ""src/a.js"",
      ""declarations"": [
        { ""kind"": ""class"", ""name"": ""Base"", ""members"": [] },
        { ""kind"": ""class"", ""name"": ""MyEl"", ""tagName"": ""my-el"", ""customElement"": true, ""description"": ""d"",
          ""superclass"": { ""name"": ""Base"", ""module"": ""src/a.js"" },
          ""attributes"": [ { ""name"": ""open"", ""fieldName"": ""open"", ""type"": { ""text"": ""boolean"" } } ],
          ""members"": [
            { ""kind"": ""field"", ""name"": ""open"", ""type"": { ""text"": ""boolean"" }, ""privacy"": ""public"" },
            { ""kind"": ""field"", ""name"": ""_x"", ""privacy"": ""private"" },
            { ""kind"": ""method"", ""name"": ""go"", ""parameters"": [ { ""name"": ""n"", ""type"": { ""text"": ""number"" }, ""optional"": true } ], ""return"": { ""type"": { ""text"": ""void"" } } },
            { ""kind"": ""method"", ""name"": ""stat"", ""static"": true }
          ],
          ""events"": [ { ""name"": ""my-open"", ""type"": { ""text"": ""CustomEvent"" } } ],
          ""slots"": [ { ""name"": """", ""description"": ""main"" }, { ""name"": ""footer"" } ],
          ""cssParts"": [ { ""name"": ""base"" } ],
          ""cssProperties"": [ { ""name"": ""--my-color"" } ] },
        { ""kind"": ""function"", ""name"": ""helper"" },
        { ""kind"": ""mixin"", ""name"": ""M"" },
        { ""kind"": ""class"", ""name"": ""Late"" }
      ],
      ""exports"": [ { ""kind"": ""custom-element-definition"", ""name"": ""my-late"", ""declaration"": { ""name"": ""Late"", ""module"": ""src/a.js"" } } ]
    }
  ]
}";

    [Fact]
    public void Elements_carry_tag_attributes_members_events_slots_parts_and_properties()
    {
        var m = CustomElementsManifest.Read(Sample, out string? error)!;
        Assert.Null(error);
        Assert.Equal("1.0.0", m.SchemaVersion);
        // Base is a plain class and is skipped; Late becomes an element through its custom-element-definition export.
        Assert.Equal(s_expected1, m.Elements.Select(e => e.ClassName));
        var el = m.Elements[0];
        Assert.Equal("my-el", el.TagName);
        Assert.Equal("Base", el.SuperclassName);
        Assert.Equal("open", el.Attributes.Single().Name);
        Assert.Equal(s_expected2, el.Members.Select(x => x.Name));
        Assert.Equal("private", el.Members[1].Privacy);
        Assert.True(el.Members[2].Parameters.Single().Optional);
        Assert.Equal("void", el.Members[2].ReturnTypeText);
        Assert.True(el.Members[3].Static);
        Assert.Equal("my-open", el.Events.Single().Name);
        Assert.Equal("CustomEvent", el.Events[0].TypeText);
        Assert.Equal(s_expected3, el.Slots.Select(s => s.Name));
        Assert.Equal("base", el.CssParts.Single().Name);
        Assert.Equal("--my-color", el.CssProperties.Single().Name);
        Assert.Equal("my-late", m.Elements[1].TagName);
        Assert.Equal(2, m.TaggedCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"modules\": 3}")]
    [InlineData("{\"modules\": []} trailing")]
    public void Text_that_is_not_a_manifest_is_reported_not_thrown(string text)
    {
        Assert.Null(CustomElementsManifest.Read(text, out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void An_empty_manifest_has_no_elements()
    {
        var m = CustomElementsManifest.Read("{\"schemaVersion\":\"1.0.0\",\"modules\":[]}", out _)!;
        Assert.Empty(m.Elements);
    }

    [Fact]
    public void The_json_reader_handles_escapes_order_and_hostile_depth()
    {
        var v = JsonReader.Parse("{\"b\":1,\"a\":\"x\\n\\u0041\\\"\",\"c\":[true,null,-1.5e2]}", out _)!;
        Assert.Equal(s_expected4, v.AsObject.Select(x => x.Key));
        Assert.Equal("x\nA\"", v["a"].AsString);
        Assert.True(v["c"].AsArray[0].IsTrue);
        Assert.Equal(-150, v["c"].AsArray[2].Number);
        Assert.Null(JsonReader.Parse(new string('[', 100000) + new string(']', 100000), out string? error));
        Assert.Contains("deep", error);
    }
}
