using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.PlatformTests;

namespace RecursiveAI.OneWebRuntime.BrowserTests;

/// <summary>The page the test host runs in, with the stage markup restored before each test.</summary>
internal sealed class BrowserFixture : IPlatformFixture
{
    public Document Document => BrowserWeb.Document;

    public Task SettleAsync() => BrowserWeb.SettleAsync();

    public void Reset() => Document.GetElementById("root")!.InnerHTML = Check.Stage;
}
