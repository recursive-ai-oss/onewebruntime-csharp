using System.Collections.Generic;
using System.Text.Json.Nodes;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public class ComparatorTests
{
    private static JsonObject Log(params string[] entries)
    {
        JsonArray a = [];
        foreach (string e in entries) { a.Add(JsonNode.Parse(e)); }
        return new JsonObject { ["format"] = "x", ["engine"] = "e", ["entries"] = a };
    }

    [Fact]
    public void Identical_logs_have_no_divergence_and_the_engine_label_is_ignored()
    {
        JsonObject a = Log("""{"step":0,"op":"snapshot","dom":["<a>"],"events":[]}""");
        JsonObject b = Log("""{"step":0,"op":"snapshot","dom":["<a>"],"events":[]}""");
        b["engine"] = "other";
        Assert.Empty(Comparator.Compare(a, b));
    }

    [Fact]
    public void Names_every_divergence_with_step_and_path()
    {
        JsonObject a = Log("""{"step":0,"op":"click","point":{"x":10,"y":5}}""", """{"step":1,"op":"snapshot","events":[{"type":"click","target":"b"},{"type":"x"}]}""");
        JsonObject b = Log("""{"step":0,"op":"click","point":{"x":10,"y":9}}""", """{"step":1,"op":"snapshot","events":[{"type":"click","target":"i"}]}""");
        List<Divergence> d = Comparator.Compare(a, b);
        Assert.Contains(d, x => x.Step == 0 && x.Path == "point.y");
        Assert.Contains(d, x => x.Step == 1 && x.Path == "events.length");
        Assert.Contains(d, x => x.Step == 1 && x.Path == "events[0].target" && x.Expected == "\"b\"" && x.Actual == "\"i\"");
        Assert.DoesNotContain(d, x => x.Path == "point.x");
    }

    [Fact]
    public void Rect_numbers_use_the_length_tolerance()
    {
        JsonObject a = Log("""{"step":0,"op":"snapshot","rects":{"#a":{"x":8,"width":100}}}""");
        JsonObject b = Log("""{"step":0,"op":"snapshot","rects":{"#a":{"x":8.4,"width":101}}}""");
        List<Divergence> d = Comparator.Compare(a, b);
        Assert.Single(d);
        Assert.Equal("rects.#a.width", d[0].Path);
    }

    [Fact]
    public void One_inserted_dom_line_is_one_divergence()
    {
        JsonObject a = Log("""{"step":0,"op":"snapshot","dom":["<html>","  <body>","    <p>","    <i>"]}""");
        JsonObject b = Log("""{"step":0,"op":"snapshot","dom":["<html>","  <body>","    <b>","    <p>","    <i>"]}""");
        List<Divergence> d = Comparator.Compare(a, b);
        Assert.Single(d);
        Assert.Equal("dom[+2]", d[0].Path);
    }

    [Fact]
    public void A_missing_entry_is_reported_for_the_log()
    {
        List<Divergence> d = Comparator.Compare(Log("""{"step":0,"op":"eval"}"""), Log());
        Assert.Single(d);
        Assert.Equal(-1, d[0].Step);
    }

    [Fact]
    public void Pixel_file_names_are_not_compared()
    {
        JsonObject a = Log("""{"step":0,"op":"snapshot","pixels":"a.png"}""");
        JsonObject b = Log("""{"step":0,"op":"snapshot","pixels":"b.png"}""");
        Assert.Empty(Comparator.Compare(a, b));
    }
}
