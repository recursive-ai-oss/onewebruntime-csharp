using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Threading.Tasks;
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
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        JSHost.GlobalThis.SetProperty("__owrResults", System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        Console.WriteLine("browser tests: " + results.Count(r => r.Outcome == "pass") + " passed, " + results.Count(r => r.Outcome == "fail") + " failed");
    }
}
