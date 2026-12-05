using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.WasmSmoke;

/// <summary>The smallest program that uses the browser backend: the publish of this app is the trim and size check for it.</summary>
internal static class Program
{
    private static async Task Main()
    {
        await BrowserWeb.InitializeAsync();
        Console.WriteLine(BrowserWeb.Document.Title);
    }
}
