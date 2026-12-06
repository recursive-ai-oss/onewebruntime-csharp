using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// The script engine counts allocation and fuel as totals over a realm's whole life and never gives them back. A page that stays open
/// must not be ended by such a budget, so page and worker realms run without them unless the host sets limits of its own.
/// </summary>
public sealed class AllocationBudgetTests
{
    private const string Chunk = "'x'.repeat(40000000).length"; // charges 80 MB each time it runs; the string is garbage straight away

    private static ScriptingContext NewPage(EngineLimits? limits = null) =>
        new(new WebHost { SynchronizationContext = new ManualSynchronizationContext(), ScriptLimits = limits }, new Uri("https://example.test/"), MutableDocument.Parse("<div id=a></div>"));

    [Fact]
    public void A_page_realm_survives_far_more_than_the_engines_default_allocation_budget()
    {
        ScriptingContext page = NewPage();
        for (int i = 0; i < 60; i++) // 4.8 GB requested in total, over twice the engine's 2 GiB default
        {
            page.Engine.Evaluate(Chunk);
        }
    }

    [Fact]
    public void A_host_that_sets_limits_gets_the_lifetime_budget_and_a_new_realm_starts_again()
    {
        var limits = new EngineLimits { MaxAllocatedBytes = 2L << 30 };
        ScriptingContext page = NewPage(limits);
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
        NewPage(limits).Engine.Evaluate(Chunk);
    }

    [Fact]
    public void Fuel_is_unbounded_by_default_and_the_host_can_still_bound_it()
    {
        // The engine's default is 4e9 steps, which takes minutes to spend; the test checks that the limit the host sets reaches the realm and
        // that the default does not stop a loop of the same size.
        const string Loop = "let n = 0; for (let i = 0; i < 3000000; i++) { n += i; } n";
        var thrown = Assert.Throws<JsLimitException>(() => NewPage(new EngineLimits { Fuel = 1_000_000 }).Engine.Evaluate(Loop));
        Assert.Equal(LimitKind.Fuel, thrown.Kind);
        NewPage().Engine.Evaluate(Loop);
    }
}
