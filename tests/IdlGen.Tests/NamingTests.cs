using System.Linq;
using RecursiveAI.OneWebRuntime.IdlGen;
using Xunit;

namespace RecursiveAI.IdlGen.Tests;

public sealed class NamingTests
{
    [Theory]
    [InlineData("querySelector", "QuerySelector")]
    [InlineData("innerHTML", "InnerHTML")]
    [InlineData("getElementById", "GetElementById")]
    [InlineData("x", "X")]
    [InlineData("URL", "URL")]
    public void Members_upper_case_the_first_letter_only(string idl, string cs) => Assert.Equal(cs, Naming.MemberName(idl));

    [Theory]
    [InlineData("HTMLElement")]
    [InlineData("XMLHttpRequest")]
    [InlineData("URLSearchParams")]
    public void Types_keep_their_spec_name(string idl) => Assert.Equal(idl, Naming.TypeName(idl));

    [Theory]
    [InlineData("DOCUMENT_POSITION_PRECEDING", "DocumentPositionPreceding")]
    [InlineData("ELEMENT_NODE", "ElementNode")]
    [InlineData("TEXTURE0", "Texture0")]
    [InlineData("NONE", "None")]
    public void Constants_become_pascal_case(string idl, string cs) => Assert.Equal(cs, Naming.ConstantName(idl));

    [Theory]
    [InlineData("no-cors", "NoCors")]
    [InlineData("text/html", "TextHtml")]
    [InlineData("", "Empty")]
    [InlineData("2d", "_2d")]
    [InlineData("ltr", "Ltr")]
    [InlineData("UTF-8", "Utf8")]
    [InlineData("arrayBuffer", "ArrayBuffer")]
    [InlineData("same-origin", "SameOrigin")]
    public void Enum_values_become_members(string value, string cs) => Assert.Equal(cs, Naming.EnumMemberName(value));

    [Theory]
    [InlineData("object", "@object")]
    [InlineData("event", "@event")]
    [InlineData("options", "options")]
    [InlineData("namespace", "@namespace")]
    public void Parameters_escape_keywords(string idl, string cs) => Assert.Equal(cs, Naming.ParameterName(idl));

    [Theory]
    [InlineData("onclick", "Click", "click")]
    [InlineData("onreadystatechange", "ReadyStateChange", "readystatechange")]
    [InlineData("ondomcontentloaded", "DOMContentLoaded", "domcontentloaded")]
    [InlineData("onerror", "Error", "error")]
    public void Event_handler_attributes_become_events(string attr, string name, string type)
    {
        Assert.Equal(name, Naming.EventName(attr));
        Assert.Equal(type, Naming.EventType(attr));
    }

    [Fact]
    public void Event_handler_attributes_are_recognised_by_type_and_name()
    {
        var m = IdlModel.FromTexts(("a.idl", "interface X { attribute EventHandler onclick; attribute OnErrorEventHandler onerror; attribute DOMString only; static attribute EventHandler onstatic; };"));
        var attrs = m.Interfaces["X"].Members.OfType<IdlAttribute>().ToDictionary(a => a.Name);
        Assert.True(Naming.IsEventHandlerAttribute(attrs["onclick"]));
        Assert.True(Naming.IsEventHandlerAttribute(attrs["onerror"]));
        Assert.False(Naming.IsEventHandlerAttribute(attrs["only"]));
        Assert.False(Naming.IsEventHandlerAttribute(attrs["onstatic"]));
    }

    [Theory]
    [InlineData("dom.idl", "RecursiveAI.OneWebRuntime.Dom")]
    [InlineData("cssom-view.idl", "RecursiveAI.OneWebRuntime.Cssom")]
    [InlineData("IndexedDB", "RecursiveAI.OneWebRuntime.IndexedDb")]
    [InlineData("xhr.idl", "RecursiveAI.OneWebRuntime.Fetch")]
    [InlineData("geolocation.idl", "RecursiveAI.OneWebRuntime.Geolocation")]
    [InlineData("css-view-transitions.idl", "RecursiveAI.OneWebRuntime.CssViewTransitions")]
    public void Spec_groups_become_namespaces(string file, string ns) => Assert.Equal(ns, Naming.GroupNamespace(file));
}

public sealed class TypeMapperTests
{
    private static readonly IdlModel s_model = IdlModel.FromTexts(("t.idl", """
        typedef (DOMString or USVString) Text; typedef (A or B) AorB; interface A {}; interface B {}; interface C {};
        enum E { "x" }; dictionary D {};
        interface X {
          attribute (A or (B or C))? u; attribute (A or B or DOMString or USVString) w; attribute AorB? t; attribute Text s;
          attribute (A or DOMString?) n; attribute (any or A) y;
          attribute Promise<undefined> p0; attribute Promise<sequence<A>> p1; attribute record<DOMString, A> r; attribute FrozenArray<long> f;
          attribute E? e; attribute D? d; attribute unsigned long long ull; attribute unrestricted double ud; attribute any a;
          attribute Uint8Array bytes; attribute ArrayBuffer buf; attribute bigint big; attribute async_sequence<A> seq;
        };
        """));

    private static string Of(string attr) =>
        new TypeMapper(s_model).Map(s_model.Interfaces["X"].Members.OfType<IdlAttribute>().Single(a => a.Name == attr).Type);

    [Theory]
    [InlineData("ull", "ulong")]
    [InlineData("ud", "double")]
    [InlineData("a", "object?")]
    [InlineData("s", "string")]
    [InlineData("e", "E?")]
    [InlineData("d", "D?")]
    [InlineData("p0", "System.Threading.Tasks.Task")]
    [InlineData("p1", "System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<A>>")]
    [InlineData("r", "System.Collections.Generic.IReadOnlyDictionary<string, A>")]
    [InlineData("f", "System.Collections.Generic.IReadOnlyList<int>")]
    [InlineData("bytes", "System.Memory<byte>")]
    [InlineData("buf", "System.Memory<byte>")]
    [InlineData("big", "System.Numerics.BigInteger")]
    [InlineData("seq", "System.Collections.Generic.IAsyncEnumerable<A>")]
    // Nested unions flatten, a nullable union is a nullable union struct, equal C# types collapse, a typedef resolves.
    [InlineData("u", "RecursiveAI.OneWebRuntime.Union<A, B, C>?")]
    [InlineData("w", "RecursiveAI.OneWebRuntime.Union<A, B, string>")]
    [InlineData("t", "RecursiveAI.OneWebRuntime.Union<A, B>?")]
    [InlineData("n", "RecursiveAI.OneWebRuntime.Union<A, string>?")]
    [InlineData("y", "RecursiveAI.OneWebRuntime.Union<object, A>?")]
    public void Types_map(string attr, string expected) => Assert.Equal(expected, Of(attr));
}
