using System;
using System.Collections.Generic;
using System.Linq;

namespace RecursiveAI.OneWebRuntime.IdlGen;

/// <summary>
/// A recursive-descent parser for Web IDL (https://webidl.spec.whatwg.org/ §2 "Interface definition language").
/// Parses one file into its definitions; merging partials and mixins across files is <see cref="IdlModel"/>'s job.
/// </summary>
internal sealed class IdlParser
{
    // Types nest only through unions and generics; real IDL stays under five levels, so this bound only stops hostile input.
    private const int MaxTypeDepth = 64;

    private readonly List<Token> _tokens;
    private readonly string _file;
    private int _pos;
    private int _depth;

    private IdlParser(List<Token> tokens, string file)
    {
        _tokens = tokens;
        _file = file;
    }

    /// <summary>Parses one IDL file. Throws <see cref="IdlParseException"/> on a syntax error.</summary>
    /// <param name="text">The file's text.</param>
    /// <param name="file">The file name recorded on every definition and member.</param>
    public static IReadOnlyList<IdlDefinition> Parse(string text, string file)
    {
        var p = new IdlParser(IdlLexer.Tokenize(text, file), file);
        var result = new List<IdlDefinition>();
        while (p.Peek.Kind != TokenKind.End)
        {
            result.Add(p.ParseDefinition());
        }
        return result;
    }

    private Token Peek => _tokens[_pos];

    private Token PeekAt(int n) => _tokens[Math.Min(_pos + n, _tokens.Count - 1)];

    private Token Next() => _tokens[_pos < _tokens.Count - 1 ? _pos++ : _pos];

    private IdlParseException Error(string message, Token? at = null)
    {
        var t = at ?? Peek;
        return new IdlParseException(_file, t.Line, t.Column, message + " (at '" + t.Text + "')");
    }

    private bool IsIdent(string word) => Peek.Kind == TokenKind.Identifier && Peek.Text == word;

    private bool IsPunct(string p) => Peek.Kind == TokenKind.Other && Peek.Text == p;

    private bool TryIdent(string word)
    {
        if (IsIdent(word))
        {
            _pos++;
            return true;
        }
        return false;
    }

    private bool TryPunct(string p)
    {
        if (IsPunct(p))
        {
            _pos++;
            return true;
        }
        return false;
    }

    private void ExpectPunct(string p)
    {
        if (!TryPunct(p))
        {
            throw Error("expected '" + p + "'");
        }
    }

    private void ExpectIdent(string word)
    {
        if (!TryIdent(word))
        {
            throw Error("expected '" + word + "'");
        }
    }

    // Identifier names drop the optional leading underscore that escapes keywords (Web IDL §2.2 "identifier").
    private string Name()
    {
        if (Peek.Kind != TokenKind.Identifier)
        {
            throw Error("expected an identifier");
        }
        string s = Next().Text;
        return s.Length > 1 && s[0] == '_' ? s.Substring(1) : s;
    }

    // ---- Extended attributes (§2.2) ----

    private List<IdlExtAttr> ParseExtAttrs()
    {
        var list = new List<IdlExtAttr>();
        if (!IsPunct("["))
        {
            return list;
        }
        _pos++;
        while (true)
        {
            list.Add(ParseExtAttr());
            if (TryPunct(","))
            {
                continue;
            }
            ExpectPunct("]");
            break;
        }
        return list;
    }

    private IdlExtAttr ParseExtAttr()
    {
        string name = Name();
        if (TryPunct("="))
        {
            var t = Peek;
            switch (t.Kind)
            {
                case TokenKind.Identifier:
                    _pos++;
                    if (IsPunct("("))
                    {
                        var args = ParseArgumentList();
                        return new IdlExtAttr(name, ExtAttrForm.NamedArgList, [t.Text], args);
                    }
                    return new IdlExtAttr(name, ExtAttrForm.Ident, [t.Text], []);
                case TokenKind.String:
                    _pos++;
                    return new IdlExtAttr(name, ExtAttrForm.String, [t.Text], []);
                case TokenKind.Integer:
                case TokenKind.Decimal:
                    _pos++;
                    return new IdlExtAttr(name, ExtAttrForm.Number, [t.Text], []);
                case TokenKind.Other when t.Text == "*":
                    _pos++;
                    return new IdlExtAttr(name, ExtAttrForm.Wildcard, ["*"], []);
                case TokenKind.Other when t.Text == "(":
                    _pos++;
                    var values = new List<string>();
                    while (true)
                    {
                        if (Peek.Kind is TokenKind.Identifier or TokenKind.String or TokenKind.Integer)
                        {
                            values.Add(Next().Text);
                        }
                        else if (IsPunct("*"))
                        {
                            _pos++;
                            values.Add("*");
                        }
                        else
                        {
                            throw Error("expected a value in the identifier list");
                        }
                        if (TryPunct(","))
                        {
                            continue;
                        }
                        ExpectPunct(")");
                        break;
                    }
                    return new IdlExtAttr(name, ExtAttrForm.IdentList, values, []);
                default:
                    throw Error("unsupported extended attribute value");
            }
        }
        if (IsPunct("("))
        {
            return new IdlExtAttr(name, ExtAttrForm.ArgList, [], ParseArgumentList());
        }
        return new IdlExtAttr(name, ExtAttrForm.NoArgs, [], []);
    }

    // ---- Definitions (§2.2) ----

    private IdlDefinition ParseDefinition()
    {
        var ext = ParseExtAttrs();
        if (TryIdent("callback"))
        {
            if (TryIdent("interface"))
            {
                return ParseInterfaceBody(ext, isPartial: false, isCallback: true, isMixin: false);
            }
            string name = Name();
            ExpectPunct("=");
            var ret = ParseType();
            var args = ParseArgumentList();
            ExpectPunct(";");
            return new IdlCallback(name, ret, args, ext, _file);
        }
        if (TryIdent("partial"))
        {
            if (TryIdent("interface"))
            {
                bool mixin = TryIdent("mixin");
                return ParseInterfaceBody(ext, isPartial: true, isCallback: false, isMixin: mixin);
            }
            if (TryIdent("dictionary"))
            {
                return ParseDictionary(ext, isPartial: true);
            }
            if (TryIdent("namespace"))
            {
                return ParseNamespace(ext, isPartial: true);
            }
            throw Error("expected 'interface', 'dictionary' or 'namespace' after 'partial'");
        }
        if (TryIdent("interface"))
        {
            bool mixin = TryIdent("mixin");
            return ParseInterfaceBody(ext, isPartial: false, isCallback: false, isMixin: mixin);
        }
        if (TryIdent("dictionary"))
        {
            return ParseDictionary(ext, isPartial: false);
        }
        if (TryIdent("namespace"))
        {
            return ParseNamespace(ext, isPartial: false);
        }
        if (TryIdent("enum"))
        {
            string name = Name();
            ExpectPunct("{");
            var values = new List<string>();
            while (true)
            {
                if (Peek.Kind != TokenKind.String)
                {
                    throw Error("expected an enum value string");
                }
                values.Add(Next().Text);
                if (TryPunct(","))
                {
                    if (IsPunct("}"))
                    {
                        _pos++;
                        break;
                    }
                    continue;
                }
                ExpectPunct("}");
                break;
            }
            ExpectPunct(";");
            return new IdlEnum(name, values, ext, _file);
        }
        if (TryIdent("typedef"))
        {
            var type = ParseType();
            string name = Name();
            ExpectPunct(";");
            return new IdlTypedef(name, type, ext, _file);
        }
        if (Peek.Kind == TokenKind.Identifier && PeekAt(1).Kind == TokenKind.Identifier && PeekAt(1).Text == "includes")
        {
            string target = Name();
            ExpectIdent("includes");
            string mixin = Name();
            ExpectPunct(";");
            return new IdlIncludes(target, mixin, ext, _file);
        }
        throw Error("expected a definition");
    }

    private IdlInterface ParseInterfaceBody(List<IdlExtAttr> ext, bool isPartial, bool isCallback, bool isMixin)
    {
        string name = Name();
        string? parent = null;
        if (TryPunct(":"))
        {
            parent = Name();
        }
        ExpectPunct("{");
        var members = new List<IdlMember>();
        while (!IsPunct("}"))
        {
            members.Add(ParseInterfaceMember());
        }
        ExpectPunct("}");
        ExpectPunct(";");
        return new IdlInterface(name, parent, isMixin, isPartial, isCallback, members, ext, _file);
    }

    private IdlNamespace ParseNamespace(List<IdlExtAttr> ext, bool isPartial)
    {
        string name = Name();
        ExpectPunct("{");
        var members = new List<IdlMember>();
        while (!IsPunct("}"))
        {
            members.Add(ParseInterfaceMember());
        }
        ExpectPunct("}");
        ExpectPunct(";");
        return new IdlNamespace(name, isPartial, members, ext, _file);
    }

    private IdlDictionary ParseDictionary(List<IdlExtAttr> ext, bool isPartial)
    {
        string name = Name();
        string? parent = null;
        if (TryPunct(":"))
        {
            parent = Name();
        }
        ExpectPunct("{");
        var members = new List<IdlDictionaryMember>();
        while (!IsPunct("}"))
        {
            var mext = ParseExtAttrs();
            bool required = TryIdent("required");
            var type = ParseType();
            string mname = Name();
            IdlValue? def = null;
            if (TryPunct("="))
            {
                def = ParseValue();
            }
            ExpectPunct(";");
            members.Add(new IdlDictionaryMember(mname, type, required, def, mext, _file));
        }
        ExpectPunct("}");
        ExpectPunct(";");
        return new IdlDictionary(name, parent, isPartial, members, ext, _file);
    }

    // ---- Members (§2.4 - §2.9) ----

    private IdlMember ParseInterfaceMember()
    {
        var ext = ParseExtAttrs();

        if (TryIdent("const"))
        {
            var type = ParseType();
            string name = Name();
            ExpectPunct("=");
            var value = ParseValue();
            ExpectPunct(";");
            return new IdlConst(name, type, value, ext, _file);
        }
        if (IsIdent("constructor") && PeekAt(1).Kind == TokenKind.Other && PeekAt(1).Text == "(")
        {
            _pos++;
            var args = ParseArgumentList();
            ExpectPunct(";");
            return new IdlConstructor(args, ext, _file);
        }
        if (IsIdent("iterable") || IsIdent("maplike") || IsIdent("setlike") || IsIdent("async_iterable") ||
            (IsIdent("readonly") && (PeekAt(1).Text is "maplike" or "setlike")))
        {
            return ParseCollection(ext);
        }

        bool isStatic = false, isReadonly = false, isInherit = false, isStringifier = false;
        var special = IdlSpecial.None;

        if (TryIdent("static"))
        {
            isStatic = true;
        }
        else if (IsIdent("stringifier"))
        {
            _pos++;
            if (TryPunct(";"))
            {
                return new IdlOperation(null, IdlType.Named("DOMString"), [], IdlSpecial.Stringifier, false, ext, _file);
            }
            isStringifier = true;
            special = IdlSpecial.Stringifier;
        }
        else
        {
            while (Peek.Kind == TokenKind.Identifier && Peek.Text is "getter" or "setter" or "deleter")
            {
                special |= Next().Text switch { "getter" => IdlSpecial.Getter, "setter" => IdlSpecial.Setter, _ => IdlSpecial.Deleter };
            }
        }

        if (TryIdent("inherit"))
        {
            isInherit = true;
        }
        if (TryIdent("readonly"))
        {
            isReadonly = true;
        }
        if (TryIdent("attribute"))
        {
            var type = ParseType();
            string name = Name();
            ExpectPunct(";");
            return new IdlAttribute(name, type, isStatic, isReadonly, isInherit, isStringifier, ext, _file);
        }

        // An operation: ReturnType [name] (args);
        var ret = ParseType();
        string? opName = Peek.Kind == TokenKind.Identifier ? Name() : null;
        var opArgs = ParseArgumentList();
        ExpectPunct(";");
        return new IdlOperation(opName, ret, opArgs, special, isStatic, ext, _file);
    }

    private IdlCollection ParseCollection(List<IdlExtAttr> ext)
    {
        bool isReadonly = TryIdent("readonly");
        string word = Name();
        var kind = word switch
        {
            "iterable" => IdlCollectionKind.Iterable,
            "async_iterable" => IdlCollectionKind.AsyncIterable,
            "maplike" => IdlCollectionKind.Maplike,
            _ => IdlCollectionKind.Setlike,
        };
        ExpectPunct("<");
        var first = ParseType();
        IdlType? key = null;
        IdlType value = first;
        if (TryPunct(","))
        {
            key = first;
            value = ParseType();
        }
        ExpectPunct(">");
        IReadOnlyList<IdlArgument> args = [];
        if (kind == IdlCollectionKind.AsyncIterable && IsPunct("("))
        {
            args = ParseArgumentList();
        }
        ExpectPunct(";");
        return new IdlCollection(kind, key, value, isReadonly, args, ext, _file);
    }

    private List<IdlArgument> ParseArgumentList()
    {
        ExpectPunct("(");
        var args = new List<IdlArgument>();
        if (TryPunct(")"))
        {
            return args;
        }
        while (true)
        {
            var ext = ParseExtAttrs();
            bool optional = TryIdent("optional");
            var type = ParseType();
            bool variadic = Peek.Kind == TokenKind.Ellipsis;
            if (variadic)
            {
                _pos++;
            }
            string name = Name();
            IdlValue? def = null;
            if (TryPunct("="))
            {
                def = ParseValue();
            }
            // Web IDL 2.x: [Clamp], [EnforceRange], [LegacyNullToEmptyString] and the like written before an argument apply to its type.
            if (ext.Count > 0)
            {
                type = type with { ExtAttrs = [.. type.ExtAttrs, .. ext] };
            }
            args.Add(new IdlArgument(name, type, optional, variadic, def, ext));
            if (TryPunct(","))
            {
                continue;
            }
            ExpectPunct(")");
            return args;
        }
    }

    private IdlValue ParseValue()
    {
        var t = Next();
        switch (t.Kind)
        {
            case TokenKind.String:
                return new IdlValue(IdlValueKind.String, t.Text);
            case TokenKind.Integer:
                return new IdlValue(IdlValueKind.Integer, t.Text);
            case TokenKind.Decimal:
                return new IdlValue(IdlValueKind.Decimal, t.Text);
            case TokenKind.Identifier:
                return t.Text switch
                {
                    "null" => new IdlValue(IdlValueKind.Null, "null"),
                    "true" or "false" => new IdlValue(IdlValueKind.Boolean, t.Text),
                    "Infinity" => new IdlValue(IdlValueKind.Infinity, t.Text),
                    "-Infinity" => new IdlValue(IdlValueKind.NegativeInfinity, t.Text),
                    "NaN" => new IdlValue(IdlValueKind.NaN, t.Text),
                    _ => throw Error("unsupported value", t),
                };
            case TokenKind.Other when t.Text == "[":
                ExpectPunct("]");
                return new IdlValue(IdlValueKind.EmptySequence, "[]");
            case TokenKind.Other when t.Text == "{":
                ExpectPunct("}");
                return new IdlValue(IdlValueKind.EmptyDictionary, "{}");
            default:
                throw Error("expected a value", t);
        }
    }

    // ---- Types (§2.13) ----

    private IdlType ParseType()
    {
        if (++_depth > MaxTypeDepth)
        {
            throw Error("type nesting is too deep");
        }
        try
        {
            var ext = ParseExtAttrs();
            IdlType type;
            if (TryPunct("("))
            {
                var members = new List<IdlType> { ParseType() };
                while (TryIdent("or"))
                {
                    members.Add(ParseType());
                }
                if (members.Count < 2)
                {
                    throw Error("a union type needs at least two member types");
                }
                ExpectPunct(")");
                type = new IdlType(IdlTypeKind.Union, "", members, false, ext);
            }
            else
            {
                type = ParseNonUnionType(ext);
            }
            if (TryPunct("?"))
            {
                type = type with { Nullable = true };
            }
            return type;
        }
        finally
        {
            _depth--;
        }
    }

    private IdlType ParseNonUnionType(List<IdlExtAttr> ext)
    {
        if (Peek.Kind != TokenKind.Identifier)
        {
            throw Error("expected a type");
        }
        string word = Peek.Text;
        switch (word)
        {
            case "sequence" or "FrozenArray" or "ObservableArray" or "Promise" or "async_sequence" when PeekAt(1).Text == "<":
            {
                _pos += 2;
                var arg = ParseType();
                ExpectPunct(">");
                return new IdlType(IdlTypeKind.Generic, word, [arg], false, ext);
            }
            case "record" when PeekAt(1).Text == "<":
            {
                _pos += 2;
                var key = ParseType();
                ExpectPunct(",");
                var value = ParseType();
                ExpectPunct(">");
                return new IdlType(IdlTypeKind.Generic, "record", [key, value], false, ext);
            }
            case "unsigned":
            {
                _pos++;
                return new IdlType(IdlTypeKind.Named, "unsigned " + ParseIntegerWord(), [], false, ext);
            }
            case "unrestricted":
            {
                _pos++;
                string f = Name();
                if (f is not ("float" or "double"))
                {
                    throw Error("expected 'float' or 'double' after 'unrestricted'");
                }
                return new IdlType(IdlTypeKind.Named, "unrestricted " + f, [], false, ext);
            }
            case "short" or "long":
                return new IdlType(IdlTypeKind.Named, ParseIntegerWord(), [], false, ext);
            default:
                return new IdlType(IdlTypeKind.Named, Name(), [], false, ext);
        }
    }

    private string ParseIntegerWord()
    {
        if (TryIdent("short"))
        {
            return "short";
        }
        if (TryIdent("long"))
        {
            return TryIdent("long") ? "long long" : "long";
        }
        throw Error("expected 'short' or 'long'");
    }
}

/// <summary>Formats IDL types back to Web IDL text, for messages and tests.</summary>
internal static class IdlText
{
    /// <summary>Formats a type the way it is written in IDL, without extended attributes.</summary>
    public static string Format(IdlType t)
    {
        string core = t.Kind switch
        {
            IdlTypeKind.Named => t.Name,
            IdlTypeKind.Generic => t.Name + "<" + string.Join(", ", t.Arguments.Select(Format)) + ">",
            _ => "(" + string.Join(" or ", t.Arguments.Select(Format)) + ")",
        };
        return t.Nullable ? core + "?" : core;
    }
}
