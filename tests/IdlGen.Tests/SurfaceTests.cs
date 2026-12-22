using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.IdlGen.Tests;

public sealed class SurfaceTests
{
    private const string Idl = """
        [Exposed=Window]
        interface Thing {
          constructor(DOMString name, optional boolean flag = false);
          readonly attribute DOMString name;
          attribute long? count;
          undefined add(Thing other, optional DOMString label = "x", optional long n);
          getter Thing? item(unsigned long index);
          readonly attribute unsigned long length;
          iterable<Thing>;
          attribute EventHandler onclick;
        };
        callback EventHandlerNonNull = any (Event event);
        typedef EventHandlerNonNull? EventHandler;
        interface Event {};
        enum Mode { "same-origin", "no-cors", "" };
        dictionary Opts { boolean once = false; sequence<DOMString> list = []; required DOMString name; Mode mode = "no-cors"; };
        """;

    private static SortedDictionary<string, string> Emit(params string[] implemented)
    {
        var model = IdlModel.FromTexts(("thing.idl", Idl));
        Assert.Empty(model.Diagnostics);
        var emitter = new SurfaceEmitter(model, new HashSet<string> { "thing.idl" }, new HashSet<string>(implemented), browser: false, new HandWritten());
        emitter.Emit();
        return emitter.Output;
    }

    [Fact]
    public void Unimplemented_members_get_a_stub_and_implemented_ones_do_not()
    {
        string plain = Emit()["Thing/Thing.g.cs"];
        Assert.Contains("public virtual partial string Name => throw", plain);
        Assert.Contains("private partial void Construct(string name, bool flag)", plain);
        string done = Emit("Thing|Name|-", "Thing|Construct|string,bool")["Thing/Thing.g.cs"];
        Assert.Contains("public virtual partial string Name { get; }", done);
        Assert.DoesNotContain("public virtual partial string Name =>", done);
        Assert.DoesNotContain("Construct(string name, bool flag)\n    {", done);
    }

    [Fact]
    public void Optional_arguments_become_overloads_that_forward_the_idl_defaults()
    {
        string text = Emit()["Thing/Thing.g.cs"];
        Assert.Contains("public virtual partial void Add(Thing other, string label, int? n);", text);
        Assert.Contains("public void Add(Thing other) => Add(other, \"x\", default(int?));", text);
        Assert.Contains("public Thing(string name) : this(name, false)", text);
    }

    [Fact]
    public void Named_getters_give_an_indexer_iterables_give_enumerators_and_handlers_give_events()
    {
        string text = Emit()["Thing/Thing.g.cs"];
        Assert.Contains("public Thing? this[uint index] { get => Item(index); }", text);
        Assert.Contains("System.Collections.Generic.IEnumerable<Thing>", text);
        Assert.Contains("public event System.Action<Event>? Click", text);
    }

    [Fact]
    public void Enums_and_dictionaries_carry_the_spec_strings_and_defaults()
    {
        var output = Emit();
        Assert.Contains("NoCors,", output["Thing/Mode.g.cs"]);
        Assert.Contains("Mode.NoCors => \"no-cors\"", output["Thing/Mode.g.cs"]);
        string opts = output["Thing/Opts.g.cs"];
        Assert.Contains("public bool Once { get; init; } = false;", opts);
        Assert.Contains("public required string Name { get; init; }", opts);
        Assert.Contains("Mode Mode { get; init; } = Mode.NoCors;", opts);
        Assert.Contains("IReadOnlyList<string> List { get; init; } = [];", opts);
    }

    [Fact]
    public void Scanner_finds_partial_implementations_by_type_name_and_parameter_types()
    {
        var keys = new HashSet<string>();
        ImplementedScanner.Scan("""
            namespace N;
            public partial class Thing : Base
            {
                // public virtual partial int Commented { get; }
                public virtual partial string Name => "{ partial int Tricky }";
                public virtual partial void Add(global::N.Thing other, string label = "x", int? n = null) { if (other is null) { } }
                public virtual partial Thing? this[uint index] { get => null; }
                private partial void Construct(string name, bool flag) { }
                public int Plain => 1;
            }
            public partial class Other { public virtual partial int Count { get; set; } }
            """, keys);
        Assert.Equal(
            ["Other|Count|-", "Thing|Add|Thing,string,int", "Thing|Construct|string,bool", "Thing|Name|-", "Thing|this|uint"],
            keys.Order().ToArray());
    }
}
