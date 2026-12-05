using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public class TraceTests
{
    private const string Json = """
        { "name": "t", "page": "index.html", "viewport": { "width": 400, "height": 300, "dpr": 2 },
          "steps": [
            { "op": "click", "target": "my-el >>> button" },
            { "op": "type", "text": "hi" },
            { "op": "key", "key": "Enter", "modifiers": ["shift"] },
            { "op": "wheel", "x": 5, "y": 6, "dy": 100 },
            { "op": "eval", "expr": "1+1", "label": "two" },
            { "op": "snapshot", "label": "after click", "pixels": true }
          ] }
        """;

    private static JsonNode? Answer(FakeEnginePage p, string e)
    {
        if (e.StartsWith("__owr.point(", System.StringComparison.Ordinal)) { return new JsonObject { ["x"] = 50.5, ["y"] = 20 }; }
        if (e.StartsWith("__owr.observe(", System.StringComparison.Ordinal)) { return new JsonObject { ["dom"] = new JsonArray("<html>"), ["events"] = new JsonArray() }; }
        if (e == "1+1") { return JsonValue.Create(2); }
        return null;
    }

    [Fact]
    public async Task The_runner_turns_steps_into_inputs_and_a_log()
    {
        string dir = Directory.CreateTempSubdirectory("oracle-").FullName;
        try
        {
            Trace t = Trace.Parse(Json, dir, "x");
            FakeEngineAdapter fake = new(Answer);
            TraceLog log = await TraceRunner.RunAsync(t, fake, dir, CancellationToken.None);
            FakeEnginePage page = fake.Pages.Single();
            Assert.Equal((400, 300, 2.0), (page.Spec.Width, page.Spec.Height, page.Spec.DevicePixelRatio));
            Assert.Equal("/index.html", page.Spec.PathAndQuery);
            Assert.Contains("\"my-el >>> button\"", page.Expressions[0]);
            // click = move, down, up at the resolved point; type "hi" = two key pairs; Enter with shift; one wheel.
            List<MouseInput> mouse = [.. page.Inputs.OfType<MouseInput>()];
            Assert.Equal([MouseKind.Move, MouseKind.Down, MouseKind.Up], mouse.Select(m => m.Kind));
            Assert.All(mouse, m => Assert.Equal((50.5, 20.0), (m.X, m.Y)));
            Assert.Equal(1, mouse[1].Buttons);
            Assert.Equal(0, mouse[2].Buttons);
            List<KeyInput> keys = [.. page.Inputs.OfType<KeyInput>()];
            Assert.Equal(["h", "h", "i", "i", "Enter", "Enter"], keys.Select(k => k.Key));
            Assert.Equal([true, false, true, false, true, false], keys.Select(k => k.Down));
            Assert.Equal(Modifiers.Shift, keys[4].Modifiers);
            Assert.Equal("\r", keys[4].Text);
            Assert.Single(page.Inputs.OfType<WheelInput>());
            // The log has one entry per step, and the snapshot wrote its capture.
            Assert.Equal(6, log.Entries.Count);
            Assert.Equal(2, log.Entries[4]!["value"]!.GetValue<int>());
            string png = log.Entries[5]!["pixels"]!.GetValue<string>();
            Assert.Equal("t.05-after-click.png", png);
            PixelBuffer shot = Png.Decode(File.ReadAllBytes(Path.Combine(dir, png)));
            Assert.Equal((800, 600), (shot.Width, shot.Height));   // 400x300 CSS px at dpr 2
            // The log is stable text: the same run gives the same bytes.
            string a = Path.Combine(dir, "a.json"), b = Path.Combine(dir, "b.json");
            log.Save(a);
            TraceLog again = await TraceRunner.RunAsync(t, new FakeEngineAdapter(Answer), dir, CancellationToken.None);
            again.Save(b);
            Assert.Equal(File.ReadAllBytes(a), File.ReadAllBytes(b));
            Assert.Empty(Comparator.Compare(TraceLog.Load(a), TraceLog.Load(b)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_throwing_step_is_recorded_not_fatal()
    {
        string dir = Directory.CreateTempSubdirectory("oracle-").FullName;
        try
        {
            Trace t = Trace.Parse("""{"steps":[{"op":"eval","expr":"boom"},{"op":"eval","expr":"1"}]}""", dir, "x");
            TraceLog log = await TraceRunner.RunAsync(t, new FakeEngineAdapter((_, e) => e == "boom" ? throw new PageScriptException("ReferenceError: boom") : JsonValue.Create(1)), dir, CancellationToken.None);
            Assert.Equal("ReferenceError: boom", log.Entries[0]!["error"]!.GetValue<string>());
            Assert.Equal(1, log.Entries[1]!["value"]!.GetValue<int>());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("""{"steps":[{"op":"hover"}]}""", "unknown op")]
    [InlineData("""{"steps":[{"op":"click"}]}""", "needs target or x and y")]
    [InlineData("""{"steps":[{"op":"advance"}]}""", "needs ms")]
    [InlineData("""{"viewport":{"width":0},"steps":[]}""", "viewport")]
    [InlineData("""{"clock":"fast","steps":[]}""", "clock")]
    [InlineData("""{"name":1}""", "")]
    [InlineData("not json", "not valid JSON")]
    public void Malformed_traces_name_the_problem(string json, string expected)
    {
        Assert.ThrowsAny<System.Exception>(() => Trace.Parse(json, ".", "x"));
        TraceFormatException? e = null;
        try { Trace.Parse(json, ".", "x"); } catch (TraceFormatException ex) { e = ex; } catch (System.Exception) { return; }
        Assert.Contains(expected, e!.Message);
    }

    [Fact]
    public void The_virtual_clock_adds_its_flag_before_the_page_script()
    {
        Assert.Equal("window.__owrVirtual = true;", PageScripts.For(true)[0]);
        Assert.Single(PageScripts.For(false));
        Assert.Contains("__owr", PageScripts.Init, System.StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_directory_resolver_stays_inside_its_root()
    {
        string dir = Directory.CreateTempSubdirectory("oracle-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "root"));
            File.WriteAllText(Path.Combine(dir, "root", "a.html"), "x");
            File.WriteAllText(Path.Combine(dir, "secret.txt"), "s");
            DirectoryResolver r = new(Path.Combine(dir, "root"));
            Assert.NotNull(await r.ResolveAsync("/a.html?q", CancellationToken.None));
            Assert.Null(await r.ResolveAsync("/../secret.txt", CancellationToken.None));
            Assert.Null(await r.ResolveAsync("/%2e%2e/secret.txt", CancellationToken.None));
            Assert.Null(await r.ResolveAsync("/missing", CancellationToken.None));
        }
        finally { Directory.Delete(dir, true); }
    }
}
