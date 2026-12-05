using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Generators.Mapping;

/// <summary>What kind of C# type a declaration becomes.</summary>
internal enum CsKind
{
    /// <summary>A proxy over a JavaScript object held by handle (classes and interfaces with behaviour).</summary>
    Proxy,
    /// <summary>A custom element: a typed subclass of the platform element.</summary>
    Element,
    /// <summary>A data-only interface: a settable bag of named values passed to or read from JavaScript.</summary>
    Record,
    /// <summary>An enum: a TypeScript enum, or a union of string literals, with conversions to and from the JavaScript values.</summary>
    Enum,
    /// <summary>The static facade of a module's exported functions and variables.</summary>
    Facade,
}

/// <summary>A mapped C# type expression and what the mapper learned while producing it.</summary>
internal sealed class CsT
{
    public string Text = "";
    /// <summary>The mapper had to use JsValue for something in this type (any, unknown, an unsupported construct, an unresolved name).</summary>
    public bool Fallback;
    /// <summary>The text is the C# void type.</summary>
    public bool IsVoid;
    /// <summary>Set when the type is a generated string enum (top level only); conversions go through its ToJs/FromJs.</summary>
    public CsDecl? StringEnum;
    /// <summary>Set for <c>undefined</c> and <c>null</c> alone; unions strip it into nullability.</summary>
    public bool IsNullish;
    /// <summary>The text already ends in '?'.</summary>
    public bool Nullable;

    public static CsT Of(string text) => new CsT { Text = text };
}

/// <summary>A parameter of a generated method or constructor.</summary>
internal sealed class CsParam
{
    public string Name = "";
    public CsT Type = null!;
    public bool Optional;
    public bool Rest;
}

internal enum CsMemberKind { Property, Method, Constructor, Event, Indexer, Constant, TypeParameterHolder }

/// <summary>A generated member.</summary>
internal sealed class CsMember
{
    public CsMemberKind Kind;
    public string Name = "";
    public string JsName = "";
    public CsT Type = null!;
    public List<CsParam> Params = new List<CsParam>();
    public List<string> TypeParams = new List<string>();
    public bool Static;
    public bool ReadOnly;
    public bool HidesInherited;
    public bool AsTask;
    public string? Doc;
    public string? ConstantValue;
    /// <summary>For events: the C# event argument type.</summary>
    public string? EventArgsType;
    /// <summary>For members that describe an attribute reflected by a property.</summary>
    public string? Attribute;
    public bool Fallback;
    public bool Deprecated;
    /// <summary>The module specifier a facade member or static member is imported from.</summary>
    public string? Module;
    /// <summary>A dotted path into the module for members of an exported namespace.</summary>
    public string? JsClass;
}

/// <summary>A generated C# type.</summary>
internal sealed class CsDecl
{
    /// <summary>True when another package generated into the same namespace already wrote a type of this name: it is referenced, not written again.</summary>
    public bool Skip;
    public CsKind Kind;
    public string Name = "";
    public string? BaseType;
    /// <summary>The generated type <see cref="BaseType"/> names, when it is one.</summary>
    public CsDecl? Base;
    public List<string> TypeParams = new List<string>();
    public bool Abstract;
    public string? Doc;
    /// <summary>The module specifier the JavaScript value is imported from; null when the type is only ever returned from JavaScript.</summary>
    public string? JsModule;
    /// <summary>The export name of the constructor or namespace object; null as above.</summary>
    public string? JsExport;
    public string? Tag;
    public string? ElementModule;
    public List<CsMember> Members = new List<CsMember>();
    public List<CsDecl> Nested = new List<CsDecl>();
    public List<KeyValuePair<string, string>> EnumValues = new List<KeyValuePair<string, string>>(); // C# name, JS string or number text
    public bool EnumIsString;
    public List<KeyValuePair<string, string?>> Slots = new List<KeyValuePair<string, string?>>();
    public List<KeyValuePair<string, string?>> Parts = new List<KeyValuePair<string, string?>>();
    public List<KeyValuePair<string, string?>> CssProperties = new List<KeyValuePair<string, string?>>();
    public bool HasConstructorFromHandle = true;
    public bool Deprecated;
}

/// <summary>Counts reported per package: declarations (members, functions, variables, constructors) mapped to typed C# against those that fell back to JsValue.</summary>
internal sealed class MappingStats
{
    public int Types;
    public int Members;
    public int Typed;
    public int Fallback;
    public int Skipped;
    public int Elements;
    public readonly List<string> Diagnostics = new List<string>();
}
