using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Generators.TypeScript;

// The syntax tree of a declaration file. Only what the .d.ts language can express is represented
// (TypeScript handbook, "Declaration Files" and "Modules"). Plain mutable classes keep the parser short.

/// <summary>Base of every type node.</summary>
internal abstract class TsType { }

/// <summary>A primitive keyword type: string, number, boolean, bigint, symbol, object, any, unknown, never, void, undefined, null.</summary>
internal sealed class KeywordType : TsType { public string Name = ""; }

/// <summary>A (possibly qualified) reference such as <c>Foo</c>, <c>ns.Foo</c> or <c>Promise&lt;T&gt;</c>.</summary>
internal sealed class TypeReference : TsType
{
    public List<string> Name = new List<string>();
    public List<TsType> Arguments = new List<TsType>();
    public string Joined => string.Join(".", Name);
}

/// <summary>A literal type: <c>"a"</c>, <c>1</c>, <c>-1</c>, <c>true</c>, <c>false</c>, <c>10n</c>.</summary>
internal sealed class LiteralType : TsType { public string Kind = ""; public string Value = ""; }

/// <summary>A template literal type; the raw text between the backticks is kept.</summary>
internal sealed class TemplateLiteralType : TsType { public string Raw = ""; }

internal sealed class ArrayType : TsType { public TsType Element = null!; public bool ReadOnly; }

internal sealed class TupleElement { public string? Name; public TsType Type = null!; public bool Optional; public bool Rest; }

internal sealed class TupleType : TsType { public List<TupleElement> Elements = new List<TupleElement>(); public bool ReadOnly; }

internal sealed class UnionType : TsType { public List<TsType> Types = new List<TsType>(); }

internal sealed class IntersectionType : TsType { public List<TsType> Types = new List<TsType>(); }

internal sealed class FunctionType : TsType
{
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public List<Parameter> Parameters = new List<Parameter>();
    public TsType? Return;
    public bool IsConstructor;
    public bool IsAbstract;
    public TsType? ThisType;
}

internal sealed class ObjectType : TsType { public List<Member> Members = new List<Member>(); }

internal sealed class TypeQuery : TsType { public List<string> Name = new List<string>(); public List<TsType> Arguments = new List<TsType>(); public ImportType? Import; }

internal sealed class TypeOperator : TsType { public string Operator = ""; public TsType Type = null!; }

internal sealed class IndexedAccessType : TsType { public TsType Object = null!; public TsType Index = null!; }

internal sealed class ConditionalType : TsType { public TsType Check = null!, Extends = null!, True = null!, False = null!; }

internal sealed class InferType : TsType { public string Name = ""; public TsType? Constraint; }

internal sealed class MappedType : TsType
{
    public string ReadonlyModifier = ""; // "", "+", "-"
    public string OptionalModifier = "";
    public string ParameterName = "";
    public TsType Constraint = null!;
    public TsType? NameType;
    public TsType? Value;
}

internal sealed class ImportType : TsType
{
    public string Specifier = "";
    public List<string> Qualifier = new List<string>();
    public List<TsType> Arguments = new List<TsType>();
}

internal sealed class ThisTypeNode : TsType { }

internal sealed class TypePredicate : TsType { public string Parameter = ""; public TsType? Type; public bool Asserts; }

internal sealed class TypeParameter
{
    public string Name = "";
    public TsType? Constraint;
    public TsType? Default;
    public string Modifiers = "";
}

internal sealed class Parameter
{
    public string Name = "";
    public TsType? Type;
    public bool Optional;
    public bool Rest;
}

// ---- Members of interfaces, object types and classes ----

internal enum MemberKind { Property, Method, CallSignature, ConstructSignature, Index, Getter, Setter, Constructor }

internal sealed class Member
{
    public MemberKind Kind;
    /// <summary>The property name; null for call, construct, constructor and index members. A computed name is kept as source text such as <c>[Symbol.iterator]</c>.</summary>
    public string? Name;
    public bool Computed;
    public bool Optional;
    public bool ReadOnly;
    public bool Static;
    public bool Abstract;
    public string Accessibility = ""; // "", "private", "protected", "public"
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public List<Parameter> Parameters = new List<Parameter>();
    public TsType? Type; // property type, return type, index value type
    public Parameter? IndexParameter;
    public string? Doc;
    public int Line;
}

// ---- Statements ----

internal abstract class Statement
{
    public bool Exported;
    public bool Default;
    public bool Declare;
    public string? Doc;
    public int Line;
}

internal sealed class ClassDeclaration : Statement
{
    public string Name = "";
    public bool Abstract;
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public TypeReference? Extends;
    public List<TypeReference> Implements = new List<TypeReference>();
    public List<Member> Members = new List<Member>();
}

internal sealed class InterfaceDeclaration : Statement
{
    public string Name = "";
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public List<TypeReference> Extends = new List<TypeReference>();
    public List<Member> Members = new List<Member>();
}

internal sealed class TypeAliasDeclaration : Statement
{
    public string Name = "";
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public TsType Type = null!;
}

internal sealed class EnumMember { public string Name = ""; public string? StringValue; public double? NumberValue; public bool Computed; public string? Doc; }

internal sealed class EnumDeclaration : Statement
{
    public string Name = "";
    public bool Const;
    public List<EnumMember> Members = new List<EnumMember>();
}

internal sealed class FunctionDeclaration : Statement
{
    public string Name = "";
    public List<TypeParameter> TypeParameters = new List<TypeParameter>();
    public List<Parameter> Parameters = new List<Parameter>();
    public TsType? Return;
}

internal sealed class VariableDeclaration : Statement
{
    public string Name = "";
    public TsType? Type;
    public bool Const;
}

/// <summary>A namespace, an ambient module (<c>declare module "x"</c>) or <c>declare global</c>.</summary>
internal sealed class ModuleDeclaration : Statement
{
    public string Name = "";
    /// <summary>True when <see cref="Name"/> is a string literal (an ambient or augmenting module).</summary>
    public bool IsStringName;
    public bool IsGlobal;
    public List<Statement> Body = new List<Statement>();
}

internal sealed class ImportSpecifier { public string Imported = ""; public string Local = ""; public bool TypeOnly; }

internal sealed class ImportDeclaration : Statement
{
    public string Specifier = "";
    public string? DefaultName;
    public string? Namespace;
    public List<ImportSpecifier> Named = new List<ImportSpecifier>();
    public bool TypeOnly;
}

/// <summary><c>import x = require("m")</c> or <c>import x = A.B</c>.</summary>
internal sealed class ImportEqualsDeclaration : Statement
{
    public string Name = "";
    public string? RequireSpecifier;
    public List<string> EntityName = new List<string>();
}

/// <summary><c>export { a, b as c }</c>, optionally <c>from "m"</c>.</summary>
internal sealed class ExportNamedDeclaration : Statement
{
    public string? From;
    public List<ImportSpecifier> Specifiers = new List<ImportSpecifier>(); // Imported = local name, Local = exported name
    public bool TypeOnly;
}

/// <summary><c>export * from "m"</c> or <c>export * as ns from "m"</c>.</summary>
internal sealed class ExportStarDeclaration : Statement { public string From = ""; public string? As; public bool TypeOnly; }

/// <summary><c>export = x</c> and <c>export default x</c> where x is an identifier.</summary>
internal sealed class ExportAssignment : Statement { public bool IsExportEquals; public List<string> Name = new List<string>(); public bool IsEntity = true; }

/// <summary><c>export as namespace Foo</c> (UMD global).</summary>
internal sealed class NamespaceExport : Statement { public string Name = ""; }

/// <summary>A parsed declaration file.</summary>
internal sealed class SourceFile
{
    public string Path = "";
    public List<Statement> Statements = new List<Statement>();
    public List<ReferenceDirective> References = new List<ReferenceDirective>();
    public List<string> Errors = new List<string>();
    /// <summary>True if the file has a top-level import or export: it is a module, otherwise a global script.</summary>
    public bool IsModule;
    public int DeclarationCount;
}
