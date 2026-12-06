using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.PlatformTests;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>Runs every test in the page and leaves the results where the driver reads them.</summary>
internal static class Program
{
    private static async Task Main()
    {
        await BrowserWeb.InitializeAsync();
        // The generated element classes register themselves in their assembly's module initializer, which runs when the assembly is first used.
        // Run it before the page makes elements of those tags, or they would be plain HTMLElements.
        System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(typeof(JsComponents.TabContainer.TabContainerElement).Module.ModuleHandle);
        Dictionary<string, string> query = ParseQuery(BrowserWeb.Window.Location.Search);
        if (query.TryGetValue("sample", out string? sample))
        {
            // One corpus entry, one test, one page: an app's modules cannot be unloaded, so each test starts from a fresh page.
            BrowserEntry entry = BrowserEntries.All.FirstOrDefault(e => e.Key == sample) ?? throw new InvalidOperationException("No corpus entry " + sample);
            var cases = entry.Cases.Where(c => !c.NativeOnly).ToList();
            if (!query.TryGetValue("test", out string? index))
            {
                Publish(cases.Select((c, i) => (i.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + sample + "/" + c.Name, "listed", "")).ToList());
                return;
            }

            CorpusCase chosen = cases[int.Parse(index, System.Globalization.CultureInfo.InvariantCulture)];
            var one = new List<(string Name, string Outcome, string Message)>();
            try
            {
                IAppDriver app = await entry.StartAsync();
                await chosen.Run(app);
                one.Add((sample + "/" + chosen.Name, "pass", ""));
            }
            catch (Exception ex)
            {
                one.Add((sample + "/" + chosen.Name, "fail", "page facts: " + PageFacts() + "\n" + ex));
            }

            Publish(one, chosen.AllowedPageError);
            return;
        }

        ShellHost.Define();
        var fixture = new BrowserFixture();
        var results = new List<(string Name, string Outcome, string Message)>();
        foreach (PlatformTest test in PlatformSuite.All.Concat(BrowserOnlyTests.All))
        {
            try
            {
                fixture.Reset();
                await test.Run(fixture);
                results.Add((test.Name, "pass", ""));
            }
            catch (Exception ex)
            {
                // The full exception text (type, message, stack) so a failure explains itself from the log alone.
                results.Add((test.Name, "fail", ex.ToString()));
            }
        }

        Publish(results);
    }

    // The page's own account of its state when a test failed, for the log.
    private static string PageFacts()
    {
        try
        {
            return BrowserWeb.Evaluate("typeof window.__facts === 'function' ? JSON.stringify(window.__facts()).slice(0, 1200) + ' || input: ' + (window.__owrTrace || []).slice(-14).join(' ; ') : 'no facts'");
        }
        catch (Exception e)
        {
            return "(unavailable: " + e.Message + ")";
        }
    }

    private static Dictionary<string, string> ParseQuery(string search)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string pair in search.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            values[Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq])] = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..]);
        }

        return values;
    }

    private static void Publish(List<(string Name, string Outcome, string Message)> results, string? allowedPageError = null)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartArray();
            foreach (var (name, outcome, message) in results)
            {
                json.WriteStartObject();
                json.WriteString("name", name);
                json.WriteString("outcome", outcome);
                json.WriteString("message", message);
                if (allowedPageError is not null)
                {
                    json.WriteString("allow", allowedPageError);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        JSHost.GlobalThis.SetProperty("__owrResults", System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        Console.WriteLine("browser tests: " + results.Count(r => r.Outcome == "pass") + " passed, " + results.Count(r => r.Outcome == "fail") + " failed");
    }
}
