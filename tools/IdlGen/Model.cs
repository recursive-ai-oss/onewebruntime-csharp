using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.IdlGen;

// The immutable model of Web IDL (https://webidl.spec.whatwg.org/ §2) that the parser produces and the generator reads.
// Names are stored without the optional leading underscore that Web IDL uses to escape keywords (§2.2, "_" prefix).

/// <summary>The shape of an extended attribute (Web IDL §2.2 "ExtendedAttribute" forms).</summary>
internal enum ExtAttrForm
{
    /// <summary><c>[Name]</c></summary>
    NoArgs,
    /// <summary><c>[Name(args)]</c></summary>
    ArgList,
    /// <summary><c>[Name=Identifier]</c></summary>
    Ident,
    /// <summary><c>[Name=(A,B)]</c></summary>
    IdentList,
    /// <summary><c>[Name="string"]</c></summary>
    String,
    /// <summary><c>[Name=123]</c> or <c>[Name=1.5]</c></summary>
    Number,
    /// <summary><c>[Name=*]</c></summary>
    Wildcard,
    /// <summary><c>[Name=Identifier(args)]</c></summary>
    NamedArgList,
}

/// <summary>One extended attribute such as <c>[Exposed=(Window,Worker)]</c>.</summary>
internal sealed record IdlExtAttr(
    string Name,
    ExtAttrForm Form,
    IReadOnlyList<string> Values,
    IReadOnlyList<IdlArgument> Arguments)
{
    /// <summary>The single value of an <see cref="ExtAttrForm.Ident"/>, <see cref="ExtAttrForm.String"/> or <see cref="ExtAttrForm.Number"/> attribute, else null.</summary>
    public string? Value => Values.Count == 1 ? Values[0] : null;
}

/// <summary>Kinds of IDL type (Web IDL §2.13 "Types").</summary>
internal enum IdlTypeKind
{
    /// <summary>A built-in type or a reference to a defined type by name.</summary>
    Named,
    /// <summary><c>sequence&lt;T&gt;</c>, <c>FrozenArray&lt;T&gt;</c>, <c>ObservableArray&lt;T&gt;</c>, <c>Promise&lt;T&gt;</c>, <c>record&lt;K,V&gt;</c>, <c>async_sequence&lt;T&gt;</c>.</summary>
    Generic,
    /// <summary><c>(A or B)</c></summary>
    Union,
}

/// <summary>An IDL type, possibly nullable and possibly carrying type extended attributes such as <c>[Clamp]</c>.</summary>
internal sealed record IdlType(
    IdlTypeKind Kind,
    string Name,
    IReadOnlyList<IdlType> Arguments,
    bool Nullable,
    IReadOnlyList<IdlExtAttr> ExtAttrs)
{
    /// <summary>Creates a named type with no arguments.</summary>
    public static IdlType Named(string name, bool nullable = false) =>
        new(IdlTypeKind.Named, name, [], nullable, []);

    /// <summary>True when the type is the named type <paramref name="name"/> (ignoring nullability).</summary>
    public bool Is(string name) => Kind == IdlTypeKind.Named && Name == name;

    /// <summary>Whether a type extended attribute with this name is present.</summary>
    public bool HasExtAttr(string name)
    {
        foreach (var a in ExtAttrs)
        {
            if (a.Name == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <inheritdoc />
    public override string ToString() => IdlText.Format(this);
}

/// <summary>Kinds of default or constant value (Web IDL §2.4 "DefaultValue", "ConstValue").</summary>
internal enum IdlValueKind
{
    /// <summary><c>null</c></summary>
    Null,
    /// <summary><c>true</c> or <c>false</c></summary>
    Boolean,
    /// <summary>An integer literal.</summary>
    Integer,
    /// <summary>A decimal literal.</summary>
    Decimal,
    /// <summary>A string literal; <see cref="IdlValue.Text"/> is the unquoted content.</summary>
    String,
    /// <summary><c>Infinity</c></summary>
    Infinity,
    /// <summary><c>-Infinity</c></summary>
    NegativeInfinity,
    /// <summary><c>NaN</c></summary>
    NaN,
    /// <summary><c>[]</c></summary>
    EmptySequence,
    /// <summary><c>{}</c></summary>
    EmptyDictionary,
}

/// <summary>A literal in a default value or constant.</summary>
internal sealed record IdlValue(IdlValueKind Kind, string Text);

/// <summary>An operation argument or a callback parameter.</summary>
internal sealed record IdlArgument(
    string Name,
    IdlType Type,
    bool Optional,
    bool Variadic,
    IdlValue? Default,
    IReadOnlyList<IdlExtAttr> ExtAttrs);

/// <summary>Anything declared in a definition body. <see cref="Source"/> is the file the member was declared in.</summary>
internal abstract record IdlMember(IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
{
    /// <summary>Whether an extended attribute with this name is present.</summary>
    public bool HasExtAttr(string name)
    {
        foreach (var a in ExtAttrs)
        {
            if (a.Name == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The first extended attribute with this name, or null.</summary>
    public IdlExtAttr? GetExtAttr(string name)
    {
        foreach (var a in ExtAttrs)
        {
            if (a.Name == name)
            {
                return a;
            }
        }
        return null;
    }
}

/// <summary><c>const T NAME = value;</c></summary>
internal sealed record IdlConst(string Name, IdlType Type, IdlValue Value, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
    : IdlMember(ExtAttrs, Source);

/// <summary>An attribute, including <c>static</c>, <c>readonly</c>, <c>inherit</c> and <c>stringifier</c> forms.</summary>
internal sealed record IdlAttribute(
    string Name,
    IdlType Type,
    bool IsStatic,
    bool IsReadonly,
    bool IsInherit,
    bool IsStringifier,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlMember(ExtAttrs, Source);

/// <summary>Special operation kinds (Web IDL §2.5.2).</summary>
[System.Flags]
internal enum IdlSpecial
{
    /// <summary>A regular operation.</summary>
    None = 0,
    /// <summary><c>getter</c></summary>
    Getter = 1,
    /// <summary><c>setter</c></summary>
    Setter = 2,
    /// <summary><c>deleter</c></summary>
    Deleter = 4,
    /// <summary><c>stringifier</c></summary>
    Stringifier = 8,
}

/// <summary>An operation. <see cref="Name"/> is null for an anonymous special operation or a bare <c>stringifier;</c>.</summary>
internal sealed record IdlOperation(
    string? Name,
    IdlType ReturnType,
    IReadOnlyList<IdlArgument> Arguments,
    IdlSpecial Special,
    bool IsStatic,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlMember(ExtAttrs, Source);

/// <summary><c>constructor(args);</c></summary>
internal sealed record IdlConstructor(IReadOnlyList<IdlArgument> Arguments, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
    : IdlMember(ExtAttrs, Source);

/// <summary>Which declaration form of a collection member.</summary>
internal enum IdlCollectionKind
{
    /// <summary><c>iterable&lt;V&gt;</c> or <c>iterable&lt;K, V&gt;</c></summary>
    Iterable,
    /// <summary><c>async_iterable&lt;V&gt;</c> or <c>async_iterable&lt;K, V&gt;(args)</c></summary>
    AsyncIterable,
    /// <summary><c>maplike&lt;K, V&gt;</c></summary>
    Maplike,
    /// <summary><c>setlike&lt;T&gt;</c></summary>
    Setlike,
}

/// <summary>An <c>iterable</c>, <c>async_iterable</c>, <c>maplike</c> or <c>setlike</c> declaration.</summary>
internal sealed record IdlCollection(
    IdlCollectionKind Kind,
    IdlType? KeyType,
    IdlType ValueType,
    bool IsReadonly,
    IReadOnlyList<IdlArgument> Arguments,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlMember(ExtAttrs, Source);

/// <summary>A dictionary member.</summary>
internal sealed record IdlDictionaryMember(
    string Name,
    IdlType Type,
    bool Required,
    IdlValue? Default,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlMember(ExtAttrs, Source);

/// <summary>A top-level definition. <see cref="Source"/> is the file that declared it (the first file for merged partials).</summary>
internal abstract record IdlDefinition(string Name, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
{
    /// <summary>Whether an extended attribute with this name is present.</summary>
    public bool HasExtAttr(string name)
    {
        foreach (var a in ExtAttrs)
        {
            if (a.Name == name)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The first extended attribute with this name, or null.</summary>
    public IdlExtAttr? GetExtAttr(string name)
    {
        foreach (var a in ExtAttrs)
        {
            if (a.Name == name)
            {
                return a;
            }
        }
        return null;
    }
}

/// <summary>An interface, interface mixin or callback interface, possibly partial.</summary>
internal sealed record IdlInterface(
    string Name,
    string? Parent,
    bool IsMixin,
    bool IsPartial,
    bool IsCallback,
    IReadOnlyList<IdlMember> Members,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlDefinition(Name, ExtAttrs, Source);

/// <summary>A namespace, possibly partial.</summary>
internal sealed record IdlNamespace(
    string Name,
    bool IsPartial,
    IReadOnlyList<IdlMember> Members,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlDefinition(Name, ExtAttrs, Source);

/// <summary>A dictionary, possibly partial.</summary>
internal sealed record IdlDictionary(
    string Name,
    string? Parent,
    bool IsPartial,
    IReadOnlyList<IdlDictionaryMember> Members,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlDefinition(Name, ExtAttrs, Source);

/// <summary>An enumeration; <see cref="Values"/> are the string values in declaration order.</summary>
internal sealed record IdlEnum(string Name, IReadOnlyList<string> Values, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
    : IdlDefinition(Name, ExtAttrs, Source);

/// <summary><c>typedef T Name;</c></summary>
internal sealed record IdlTypedef(string Name, IdlType Type, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
    : IdlDefinition(Name, ExtAttrs, Source);

/// <summary><c>callback Name = ReturnType (args);</c></summary>
internal sealed record IdlCallback(
    string Name,
    IdlType ReturnType,
    IReadOnlyList<IdlArgument> Arguments,
    IReadOnlyList<IdlExtAttr> ExtAttrs,
    string Source) : IdlDefinition(Name, ExtAttrs, Source);

/// <summary><c>Target includes Mixin;</c></summary>
internal sealed record IdlIncludes(string Target, string Mixin, IReadOnlyList<IdlExtAttr> ExtAttrs, string Source)
    : IdlDefinition(Target + " includes " + Mixin, ExtAttrs, Source);
