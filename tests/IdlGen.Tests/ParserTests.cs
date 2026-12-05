using System.Linq;
using RecursiveAI.OneWebRuntime.IdlGen;
using Xunit;

namespace RecursiveAI.IdlGen.Tests;

public sealed class ParserTests
{
    private static IdlModel Model(params string[] texts) =>
        IdlModel.FromTexts(texts.Select((t, i) => ($"f{i}.idl", t)).ToArray());

    [Fact]
    public void Interface_with_every_member_form()
    {
        var m = Model("""
            [Exposed=(Window,Worker), LegacyFactoryFunction=Image(optional unsigned long width, optional unsigned long height)]
            interface Thing : Base {
              constructor(DOMString a, optional (DOMString or long)? b = null, [Clamp] octet... rest);
              const unsigned short ONE_TWO = 0x10;
              const double PI = 3.14e0;
              readonly attribute DOMString id;
              [CEReactions, Reflect] attribute DOMString? className;
              static attribute long count;
              inherit attribute DOMString slot;
              stringifier;
              getter DOMString (unsigned long index);
              setter undefined (unsigned long index, DOMString value);
              deleter undefined (DOMString name);
              Promise<sequence<record<DOMString, any>>> fetchAll(optional [LegacyNullToEmptyString] DOMString x = "");
              static undefined go(optional double d = -Infinity, optional double e = NaN, optional sequence<long> s = [], optional Dict o = {});
              iterable<DOMString, long>;
              async_iterable<long>(optional Dict o);
              readonly maplike<DOMString, long>;
              setlike<DOMString>;
              stringifier attribute DOMString href;
              undefined _interface(long long a, unsigned long long b, unrestricted float c, FrozenArray<long> d);
            };
            interface Base {};
            dictionary Dict { required long a; DOMString b = "x"; };
            """);
        Assert.Empty(m.Diagnostics);
        var t = m.Interfaces["Thing"];
        Assert.Equal("Base", t.Parent);
        Assert.Equal(["Window", "Worker"], t.GetExtAttr("Exposed")!.Values);
        Assert.Equal(ExtAttrForm.NamedArgList, t.GetExtAttr("LegacyFactoryFunction")!.Form);
        var ctor = t.Members.OfType<IdlConstructor>().Single();
        Assert.True(ctor.Arguments[2].Variadic);
        Assert.Equal("(DOMString or long)?", ctor.Arguments[1].Type.ToString());
        Assert.Equal(IdlValueKind.Null, ctor.Arguments[1].Default!.Kind);
        // An attribute before the argument belongs to the argument (Web IDL "ArgumentRest"); after "optional" it belongs to the type.
        Assert.Contains(ctor.Arguments[2].ExtAttrs, a => a.Name == "Clamp");
        Assert.Equal("0x10", t.Members.OfType<IdlConst>().First().Value.Text);
        Assert.Equal(IdlValueKind.Decimal, t.Members.OfType<IdlConst>().Last().Value.Kind);
        var fetchAll = t.Members.OfType<IdlOperation>().Single(o => o.Name == "fetchAll");
        Assert.Equal("Promise<sequence<record<DOMString, any>>>", fetchAll.ReturnType.ToString());
        var go = t.Members.OfType<IdlOperation>().Single(o => o.Name == "go");
        Assert.True(go.IsStatic);
        Assert.Equal(IdlValueKind.NegativeInfinity, go.Arguments[0].Default!.Kind);
        Assert.Equal(IdlValueKind.NaN, go.Arguments[1].Default!.Kind);
        Assert.Equal(IdlValueKind.EmptySequence, go.Arguments[2].Default!.Kind);
        Assert.Equal(IdlValueKind.EmptyDictionary, go.Arguments[3].Default!.Kind);
        Assert.Contains(t.Members.OfType<IdlOperation>(), o => o.Special == IdlSpecial.Stringifier && o.Name is null);
        Assert.Contains(t.Members.OfType<IdlOperation>(), o => o.Special == IdlSpecial.Getter && o.Name is null);
        Assert.Contains(t.Members.OfType<IdlOperation>(), o => o.Special == IdlSpecial.Setter);
        Assert.Contains(t.Members.OfType<IdlOperation>(), o => o.Special == IdlSpecial.Deleter);
        // "_interface" is an escaped keyword: the underscore is not part of the name.
        Assert.Contains(t.Members.OfType<IdlOperation>(), o => o.Name == "interface");
        var kinds = t.Members.OfType<IdlCollection>().Select(c => c.Kind).ToArray();
        Assert.Equal([IdlCollectionKind.Iterable, IdlCollectionKind.AsyncIterable, IdlCollectionKind.Maplike, IdlCollectionKind.Setlike], kinds);
        Assert.True(t.Members.OfType<IdlCollection>().Single(c => c.Kind == IdlCollectionKind.Maplike).IsReadonly);
        Assert.Single(t.Members.OfType<IdlCollection>().Single(c => c.Kind == IdlCollectionKind.AsyncIterable).Arguments);
        var d = m.Dictionaries["Dict"];
        Assert.True(d.Members[0].Required);
        Assert.Equal("x", d.Members[1].Default!.Text);
    }

    [Fact]
    public void Callbacks_enums_typedefs_namespaces_and_callback_interfaces()
    {
        var m = Model("""
            callback Handler = undefined (Event e);
            callback interface Listener { undefined handleEvent(Event e); };
            enum Mode { "a", "b-c", "" };
            typedef (DOMString or sequence<DOMString>) Names;
            namespace CSS { boolean supports(CSSOMString p); readonly attribute long n; };
            interface Event {};
            """);
        Assert.Empty(m.Diagnostics);
        Assert.Equal("Event", m.Callbacks["Handler"].Arguments[0].Type.Name);
        Assert.True(m.Interfaces["Listener"].IsCallback);
        Assert.Equal(["a", "b-c", ""], m.Enums["Mode"].Values);
        Assert.Equal(IdlTypeKind.Union, m.Typedefs["Names"].Type.Kind);
        Assert.Equal(2, m.Namespaces["CSS"].Members.Count);
    }

    [Fact]
    public void Partials_merge_across_files_in_either_order_and_inherit_exposure()
    {
        var m = Model(
            "[Exposed=Window] partial interface Node { readonly attribute long extra; }; Node includes Mix;",
            "interface Node { readonly attribute long own; }; interface mixin Mix { undefined fromMix(); };",
            "partial interface mixin Mix { undefined morePartial(); };",
            "partial dictionary D { long y; }; dictionary D : E { long x; }; dictionary E {};");
        Assert.Empty(m.Diagnostics);
        var node = m.Interfaces["Node"];
        Assert.Equal(["own", "extra"], node.Members.OfType<IdlAttribute>().Select(a => a.Name));
        Assert.True(node.Members.OfType<IdlAttribute>().Single(a => a.Name == "extra").HasExtAttr("Exposed"));
        Assert.False(node.Members.OfType<IdlAttribute>().Single(a => a.Name == "own").HasExtAttr("Exposed"));
        Assert.Equal(["own", "extra", "fromMix", "morePartial"],
            m.EffectiveMembers(node).Select(x => x switch { IdlAttribute a => a.Name, IdlOperation o => o.Name, _ => null }));
        Assert.Equal(["x", "y"], m.Dictionaries["D"].Members.Select(x => x.Name));
        Assert.Equal("E", m.Dictionaries["D"].Parent);
        Assert.Equal(["Mix"], m.MixinsOf("Node"));
    }

    [Fact]
    public void Merge_problems_are_diagnostics_not_exceptions()
    {
        var m = Model(
            "partial interface Nope { };",
            "interface A {}; interface A {};",
            "X includes Y;",
            "interface B : Missing {};");
        Assert.Equal(4, m.Diagnostics.Count);
    }

    [Theory]
    [InlineData("interface A { attribute ; };")]
    [InlineData("interface A { attribute long x }")]
    [InlineData("enum E { 1 };")]
    [InlineData("interface A { undefined f((long) x); };")]
    [InlineData("/* unterminated")]
    [InlineData("interface A { const long X = ; };")]
    public void Syntax_errors_carry_a_position(string text)
    {
        var m = Model(text);
        var diagnostic = Assert.Single(m.Diagnostics);
        Assert.StartsWith("f0.idl(", diagnostic);
    }

    [Fact]
    public void Hostile_type_nesting_is_rejected_with_a_diagnostic()
    {
        string deep = string.Concat(Enumerable.Repeat("sequence<", 5000)) + "long" + string.Concat(Enumerable.Repeat(">", 5000));
        var m = Model("typedef " + deep + " T;");
        Assert.Contains("too deep", Assert.Single(m.Diagnostics));
    }
}
