using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.PlatformTests;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Runs the tests shared with the browser backend (tests/PlatformTests) on the engine: the same test source passes on both, which is what makes
/// the two implementations of the web API one API.
/// </summary>
public sealed class PlatformSharedTests
{
    private sealed class Fixture(Document document) : IPlatformFixture
    {
        public Document Document { get; } = document;

        public Task SettleAsync() => Task.CompletedTask;
    }

    public static TheoryData<string> Names()
    {
        var names = new TheoryData<string>();
        foreach (PlatformTest test in PlatformSuite.All.Where(t => t.Native))
        {
            names.Add(test.Name);
        }
        return names;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public async Task Shared_test_passes(string name)
    {
        var (_, document, _, _) = DomFixture.Make("<!doctype html><html><head></head><body><div id=\"root\">" + Check.Stage + "</div></body></html>");
        await PlatformSuite.All.Single(t => t.Name == name).Run(new Fixture(document));
    }
}
