using System.Collections.Generic;
using Xunit;

namespace RecursiveAI.OneWebRuntime.IdlGen.Tests;

/// <summary>The script side the generator emits for maplike, setlike and pair-iterable interfaces (Web IDL 3.7.9 to 3.7.12), and for the argument kinds that keep <c>undefined</c>.</summary>
public sealed class CollectionSurfaceTests
{
    private const string Idl = """
        [Exposed=Window]
        interface Registry {
          maplike<DOMString, unsigned long>;
        };
        [Exposed=Window]
        interface Bag {
          readonly setlike<DOMString>;
        };
        [Exposed=Window]
        interface Pairs {
          iterable<DOMString, DOMString>;
        };
        [Exposed=Window]
        interface Window {
          any structuredClone(any value);
          any other(any value);
        };
        """;

    // Script does not see members without behaviour, so these tests count every member as implemented.
    private sealed class Everything : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => true;

        public int GetHashCode(string obj) => 0;
    }

    private static SortedDictionary<string, string> Emit()
    {
        var model = IdlModel.FromTexts(("thing.idl", Idl));
        Assert.Empty(model.Diagnostics);
        var emitter = new SurfaceEmitter(model, new HashSet<string> { "thing.idl" }, new HashSet<string>(new Everything()) { "" }, browser: false, new HandWritten());
        emitter.Emit();
        return emitter.Output;
    }

    [Fact]
    public void A_maplike_gets_size_has_get_the_mutators_and_the_four_iteration_members()
    {
        string js = Emit()["Thing/Registry.js.g.cs"];
        foreach (string member in new[] { "\"size\"", "\"has\"", "\"get\"", "\"set\"", "\"delete\"", "\"clear\"", "\"entries\"", "\"keys\"", "\"values\"", "\"forEach\"" })
        {
            Assert.Contains(member, js);
        }

        Assert.Contains("Maplike.DefineAliases(realm, iface);", js);
        Assert.Contains("Out.Pairs(realm,", js);
        // get() answers undefined for a missing key.
        Assert.Contains("is { } got ?", js);
    }

    [Fact]
    public void A_readonly_setlike_has_no_mutators_and_keys_is_values()
    {
        string js = Emit()["Thing/Bag.js.g.cs"];
        Assert.DoesNotContain("\"add\"", js);
        Assert.DoesNotContain("\"clear\"", js);
        Assert.DoesNotContain("\"keys\"", js);
        Assert.Contains("Setlike.DefineAliases(realm, iface);", js);
    }

    [Fact]
    public void A_pair_iterable_reads_through_a_cursor_not_by_walking_from_the_start()
    {
        string js = Emit()["Thing/Pairs.js.g.cs"];
        Assert.Contains("PairCursor<string, string>.At(", js);
        Assert.DoesNotContain("i++ == index", js);
    }

    [Fact]
    public void Only_the_listed_operations_keep_undefined_for_any_arguments()
    {
        string js = Emit()["Thing/Window.js.g.cs"];
        Assert.Contains("Conv.AnyKeepUndefined(", js);
        Assert.Contains("Conv.Any(", js);
    }
}
