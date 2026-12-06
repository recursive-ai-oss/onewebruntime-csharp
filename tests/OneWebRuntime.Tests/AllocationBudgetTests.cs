using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// The script engine's allocation limit is a running total of the bytes a realm has requested over its whole life, not live memory. A
/// long-lived realm (a fuzz target that serves millions of inputs, a page that runs for hours) therefore reaches it however small each
/// task is, and a new realm starts from zero. Harnesses and hosts that recycle realms rely on both halves.
/// </summary>
public sealed class AllocationBudgetTests
{
    private static ScriptingContext NewPage() =>
        new(new WebHost { SynchronizationContext = new ManualSynchronizationContext() }, new Uri("https://example.test/"), MutableDocument.Parse("<div id=a></div>"));

    [Fact]
    public void The_allocation_limit_counts_requests_across_evaluations_and_a_new_realm_starts_again()
    {
        ScriptingContext page = NewPage();
        const string Chunk = "'x'.repeat(40000000).length"; // charges 80 MB each time it runs; the string is garbage straight away
        int runs = 0;
        JsLimitException? limit = null;
        while (limit is null && runs < 100)
        {
            try
            {
                page.Engine.Evaluate(Chunk);
                runs++;
            }
            catch (JsLimitException e)
            {
                limit = e;
            }
        }

        Assert.NotNull(limit);
        Assert.Equal(LimitKind.Memory, limit!.Kind);
        Assert.InRange(runs, 10, 40);

        // The same work in a fresh realm succeeds: the budget was the realm's history, not this input.
        ScriptingContext fresh = NewPage();
        fresh.Engine.Evaluate(Chunk);
    }
}
