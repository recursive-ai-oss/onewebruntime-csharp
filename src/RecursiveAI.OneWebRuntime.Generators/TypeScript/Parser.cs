using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Generators.TypeScript;

/// <summary>
/// Parses the declaration-file language described by the TypeScript handbook (declaration files, modules,
/// namespaces, classes, interfaces, generics, conditional/mapped/template-literal types).
/// A parse stops at the first syntax error in a file and records it; it never throws to the caller.
/// </summary>
internal sealed class Parser
{
    private sealed class ParseError : Exception
    {
        public ParseError(string message, int line) : base(message) { Line = line; }
        public int Line { get; }
    }

    private const int MaxDepth = 256;

    private readonly List<Token> _tokens;
    private int _i;
    private int _depth;
    private int _declarations;
    private bool _noConditional;

    private Parser(List<Token> tokens) { _tokens = tokens; }

    /// <summary>Parses a whole file.</summary>
    public static SourceFile ParseFile(string path, string text)
    {
        var file = new SourceFile { Path = path };
        var tokens = Lexer.Tokenize(text, out Lexer lexer);
        file.References.AddRange(lexer.References);
        if (lexer.Error != null) file.Errors.Add(path + ":" + lexer.ErrorLine + ": " + lexer.Error);
        var p = new Parser(tokens);
        try
        {
            while (p.Cur.Kind != TokenKind.End)
            {
                var s = p.ParseStatement();
                if (s != null) file.Statements.Add(s);
            }
        }
        catch (ParseError e)
        {
            file.Errors.Add(path + ":" + e.Line + ": " + e.Message);
        }
        file.DeclarationCount = p._declarations;
        file.IsModule = HasModuleSyntax(file.Statements);
        return file;
    }

    /// <summary>Parses a single type, as found in a custom-elements manifest's <c>type.text</c>. Returns null on a syntax error.</summary>
    public static TsType? ParseTypeText(string text)
    {
        var tokens = Lexer.Tokenize(text, out Lexer lexer);
        if (lexer.Error != null) return null;
        var p = new Parser(tokens);
        try
        {
            var t = p.ParseType();
            return p.Cur.Kind == TokenKind.End ? t : null;
        }
        catch (ParseError) { return null; }
    }

    private static bool HasModuleSyntax(List<Statement> statements)
    {
        foreach (var s in statements)
        {
            if (s is ImportDeclaration || s is ImportEqualsDeclaration || s is ExportNamedDeclaration || s is ExportStarDeclaration || s is ExportAssignment || s is NamespaceExport) return true;
            if (s.Exported) return true;
        }
        return false;
    }

    // ---- Token helpers ----

    private Token Cur => _tokens[_i];
    private Token PeekTok(int n = 1) => _tokens[Math.Min(_i + n, _tokens.Count - 1)];

    private ParseError Error(string message) => new ParseError(message + " (found '" + Describe(Cur) + "')", Cur.Line);

    private static string Describe(Token t) => t.Kind == TokenKind.End ? "end of file" : t.Text;

    private Token Next() { var t = _tokens[_i]; if (_i < _tokens.Count - 1) _i++; return t; }

    private bool IsP(string p) => Cur.Kind == TokenKind.Punct && Cur.Text == p;
    private bool IsId(string id) => Cur.Kind == TokenKind.Identifier && Cur.Text == id;

    private bool TryP(string p) { if (IsP(p)) { Next(); return true; } return false; }
    private bool TryId(string id) { if (IsId(id)) { Next(); return true; } return false; }

    private void ExpectP(string p) { if (!TryP(p)) throw Error("Expected '" + p + "'"); }
    private void ExpectId(string id) { if (!TryId(id)) throw Error("Expected '" + id + "'"); }

    private string ExpectIdentifier()
    {
        if (Cur.Kind != TokenKind.Identifier) throw Error("Expected an identifier");
        return Next().Text;
    }

    private void Enter() { if (++_depth > MaxDepth) throw Error("Nesting too deep"); }
    private void Leave() { _depth--; }

    private void EatSemicolon() { TryP(";"); }

    // ---- Statements ----

    private Statement? ParseStatement()
    {
        Enter();
        try { return ParseStatementCore(); }
        finally { Leave(); }
    }

    private Statement? ParseStatementCore()
    {
        if (TryP(";")) return null;
        var first = Cur;
        string? doc = first.Doc;
        int line = first.Line;
        bool exported = false, isDefault = false, declare = false;

        if (IsId("export"))
        {
            Next();
            exported = true;
            if (IsP("="))
            {
                Next();
                var ea = new ExportAssignment { IsExportEquals = true, Doc = doc, Line = line };
                ParseExportTarget(ea);
                EatSemicolon();
                return ea;
            }
            if (IsId("as") && PeekTok().Kind == TokenKind.Identifier && PeekTok().Text == "namespace")
            {
                Next(); Next();
                var ne = new NamespaceExport { Name = ExpectIdentifier(), Doc = doc, Line = line };
                EatSemicolon();
                return ne;
            }
            if (IsP("*"))
            {
                Next();
                var es = new ExportStarDeclaration { Doc = doc, Line = line };
                if (TryId("as")) es.As = ExpectModuleExportName();
                ExpectId("from");
                es.From = ExpectString();
                SkipImportAttributes();
                EatSemicolon();
                return es;
            }
            if (IsP("{") || IsId("type") && PeekTok().Is("{") || IsId("type") && PeekTok().Is("*"))
            {
                bool typeOnly = TryId("type");
                if (IsP("*"))
                {
                    Next();
                    var es = new ExportStarDeclaration { TypeOnly = typeOnly, Doc = doc, Line = line };
                    if (TryId("as")) es.As = ExpectModuleExportName();
                    ExpectId("from");
                    es.From = ExpectString();
                    SkipImportAttributes();
                    EatSemicolon();
                    return es;
                }
                var en = new ExportNamedDeclaration { TypeOnly = typeOnly, Doc = doc, Line = line };
                ParseNamedList(en.Specifiers);
                if (TryId("from")) { en.From = ExpectString(); SkipImportAttributes(); }
                EatSemicolon();
                return en;
            }
            if (IsId("default"))
            {
                Next();
                isDefault = true;
                if (!(IsId("class") || IsId("abstract") || IsId("function") || IsId("interface") || IsId("enum") || IsId("declare")))
                {
                    var ea = new ExportAssignment { IsExportEquals = false, Default = true, Exported = true, Doc = doc, Line = line };
                    ParseExportTarget(ea);
                    EatSemicolon();
                    return ea;
                }
            }
            else if (IsId("import"))
            {
                // export import a = ns.b;
                var s = ParseStatementCore();
                if (s != null) s.Exported = true;
                return s;
            }
        }

        if (IsId("declare") && !IsStatementEnd(PeekTok()))
        {
            Next();
            declare = true;
        }

        Statement? result = ParseDeclaration(doc, line);
        if (result == null) throw Error("Unexpected token");
        result.Exported = exported;
        result.Default = isDefault;
        result.Declare = declare;
        result.Doc ??= doc;
        result.Line = line;
        return result;
    }

    private static bool IsStatementEnd(Token t) => t.Kind == TokenKind.End || t.Kind == TokenKind.Punct && (t.Text == ";" || t.Text == "}" || t.Text == "=" || t.Text == ":");

    private void ParseExportTarget(ExportAssignment ea)
    {
        // `export = Foo;`, `export default Foo;`. Anything else is an expression we cannot evaluate; keep the statement but flag it.
        if (Cur.Kind == TokenKind.Identifier && !(PeekTok().Is("(") || PeekTok().Is("<")))
        {
            ea.Name.Add(Next().Text);
            while (IsP(".") && PeekTok().Kind == TokenKind.Identifier) { Next(); ea.Name.Add(Next().Text); }
            if (IsP(";") || Cur.NewLineBefore || Cur.Kind == TokenKind.End || IsP("}")) return;
        }
        ea.IsEntity = false;
        SkipExpression();
    }

    private string ExpectModuleExportName()
    {
        if (Cur.Kind == TokenKind.String || Cur.Kind == TokenKind.Identifier) return Next().Text;
        throw Error("Expected a name");
    }

    private string ExpectString()
    {
        if (Cur.Kind != TokenKind.String) throw Error("Expected a string literal");
        return Next().Text;
    }

    private void SkipImportAttributes()
    {
        // `with { type: "json" }` / `assert { ... }`
        if ((IsId("with") || IsId("assert")) && PeekTok().Is("{"))
        {
            Next();
            SkipBalanced();
        }
    }

    private void SkipBalanced()
    {
        int depth = 0;
        do
        {
            if (Cur.Kind == TokenKind.End) throw Error("Unbalanced brackets");
            if (IsP("{") || IsP("(") || IsP("[")) depth++;
            else if (IsP("}") || IsP(")") || IsP("]")) depth--;
            Next();
        } while (depth > 0);
    }

    private void ParseNamedList(List<ImportSpecifier> list)
    {
        ExpectP("{");
        while (!IsP("}"))
        {
            var spec = new ImportSpecifier();
            if (IsId("type") && (PeekTok().Kind == TokenKind.Identifier || PeekTok().Kind == TokenKind.String) && !PeekTok().Is(",") && !(PeekTok().Text == "as" && !(PeekTok(2).Kind == TokenKind.Identifier && PeekTok(2).Text == "as")))
            {
                Next();
                spec.TypeOnly = true;
            }
            spec.Imported = ExpectModuleExportName();
            spec.Local = spec.Imported;
            if (TryId("as")) spec.Local = ExpectModuleExportName();
            list.Add(spec);
            if (!TryP(",")) break;
        }
        ExpectP("}");
    }

    private Statement? ParseDeclaration(string? doc, int line)
    {
        if (Cur.Kind != TokenKind.Identifier) return null;
        switch (Cur.Text)
        {
            case "import": return ParseImport();
            case "abstract":
                if (PeekTok().Is("class")) { Next(); var c = ParseClass(); c.Abstract = true; return c; }
                return null;
            case "class": return ParseClass();
            case "interface": return ParseInterface();
            case "type":
                if (PeekTok().Kind == TokenKind.Identifier) return ParseTypeAlias();
                return null;
            case "enum": return ParseEnum(false);
            case "const":
                if (PeekTok().Is("enum")) { Next(); return ParseEnum(true); }
                return ParseVariable(true);
            case "let":
            case "var": return ParseVariable(false);
            case "function": return ParseFunction();
            case "async":
                if (PeekTok().Is("function")) { Next(); return ParseFunction(); }
                return null;
            case "namespace":
            case "module":
                return ParseModule();
            case "global":
                if (PeekTok().Is("{"))
                {
                    Next();
                    var g = new ModuleDeclaration { IsGlobal = true, Name = "global" };
                    ParseModuleBody(g);
                    _declarations++;
                    return g;
                }
                return null;
            default: return null;
        }
    }

    private Statement ParseImport()
    {
        ExpectId("import");
        var imp = new ImportDeclaration();
        if (Cur.Kind == TokenKind.String)
        {
            imp.Specifier = Next().Text;
            SkipImportAttributes();
            EatSemicolon();
            return imp;
        }
        if (IsId("type") && !PeekTok().Is(",") && !(PeekTok().Is("from") && !PeekTok(2).Is("from")))
        {
            Next();
            imp.TypeOnly = true;
        }
        if (Cur.Kind == TokenKind.Identifier)
        {
            string name = Next().Text;
            if (IsP("="))
            {
                Next();
                var ie = new ImportEqualsDeclaration { Name = name };
                if (IsId("require") && PeekTok().Is("("))
                {
                    Next(); Next();
                    ie.RequireSpecifier = ExpectString();
                    ExpectP(")");
                }
                else
                {
                    ie.EntityName.Add(ExpectIdentifier());
                    while (TryP(".")) ie.EntityName.Add(ExpectIdentifier());
                }
                EatSemicolon();
                _declarations++;
                return ie;
            }
            imp.DefaultName = name;
            if (TryP(",")) { /* followed by * as ns or { ... } */ }
        }
        if (IsP("*"))
        {
            Next();
            ExpectId("as");
            imp.Namespace = ExpectIdentifier();
        }
        else if (IsP("{"))
        {
            ParseNamedList(imp.Named);
        }
        ExpectId("from");
        imp.Specifier = ExpectString();
        SkipImportAttributes();
        EatSemicolon();
        return imp;
    }

    private ClassDeclaration ParseClass()
    {
        ExpectId("class");
        var c = new ClassDeclaration();
        c.Name = Cur.Kind == TokenKind.Identifier && !IsId("extends") && !IsId("implements") ? Next().Text : "default";
        if (IsP("<")) c.TypeParameters = ParseTypeParameters();
        if (TryId("extends"))
        {
            c.Extends = ParseHeritage();
        }
        if (TryId("implements"))
        {
            do { c.Implements.Add(ParseHeritage()); } while (TryP(","));
        }
        ExpectP("{");
        ParseMembers(c.Members, true);
        _declarations++;
        return c;
    }

    private TypeReference ParseHeritage()
    {
        Enter();
        try { return ParseHeritageCore(); }
        finally { Leave(); }
    }

    private TypeReference ParseHeritageCore()
    {
        // The extends clause is an expression with type arguments. We keep the entity name and arguments;
        // a call such as `Mixin(Base)` keeps the callee, which still names the declared base shape.
        var r = new TypeReference();
        if (IsP("("))
        {
            // (typeof Foo) style: skip the parentheses, keep the first identifier path.
            Next();
            var inner = ParseHeritage();
            ExpectP(")");
            return inner;
        }
        if (IsId("typeof")) Next();
        r.Name.Add(ExpectIdentifier());
        while (IsP(".") && PeekTok().Kind == TokenKind.Identifier) { Next(); r.Name.Add(Next().Text); }
        if (IsP("<")) r.Arguments = ParseTypeArguments();
        if (IsP("("))
        {
            SkipBalanced();
            // A mixin application: the shape is the intersection of unknown parts. The callee name is kept.
        }
        return r;
    }

    private InterfaceDeclaration ParseInterface()
    {
        ExpectId("interface");
        var d = new InterfaceDeclaration { Name = ExpectIdentifier() };
        if (IsP("<")) d.TypeParameters = ParseTypeParameters();
        if (TryId("extends"))
        {
            do { d.Extends.Add(ParseHeritage()); } while (TryP(","));
        }
        ExpectP("{");
        ParseMembers(d.Members, false);
        _declarations++;
        return d;
    }

    private TypeAliasDeclaration ParseTypeAlias()
    {
        ExpectId("type");
        var d = new TypeAliasDeclaration { Name = ExpectIdentifier() };
        if (IsP("<")) d.TypeParameters = ParseTypeParameters();
        ExpectP("=");
        d.Type = ParseType();
        EatSemicolon();
        _declarations++;
        return d;
    }

    private EnumDeclaration ParseEnum(bool isConst)
    {
        ExpectId("enum");
        var d = new EnumDeclaration { Name = ExpectIdentifier(), Const = isConst };
        ExpectP("{");
        while (!IsP("}"))
        {
            var m = new EnumMember { Doc = Cur.Doc };
            if (Cur.Kind == TokenKind.String || Cur.Kind == TokenKind.Identifier) m.Name = Next().Text;
            else throw Error("Expected an enum member name");
            if (TryP("="))
            {
                if (Cur.Kind == TokenKind.String && (PeekTok().Is(",") || PeekTok().Is("}")))
                {
                    m.StringValue = Next().Text;
                }
                else if (Cur.Kind == TokenKind.Number && (PeekTok().Is(",") || PeekTok().Is("}")))
                {
                    m.NumberValue = ParseNumber(Next().Text);
                }
                else if (IsP("-") && PeekTok().Kind == TokenKind.Number && (PeekTok(2).Is(",") || PeekTok(2).Is("}")))
                {
                    Next();
                    m.NumberValue = -ParseNumber(Next().Text);
                }
                else
                {
                    m.Computed = true;
                    SkipExpression();
                }
            }
            d.Members.Add(m);
            if (!TryP(",")) break;
        }
        ExpectP("}");
        _declarations++;
        return d;
    }

    internal static double ParseNumber(string text)
    {
        try
        {
            if (text.Length > 2 && text[0] == '0')
            {
                char k = char.ToLowerInvariant(text[1]);
                if (k == 'x') return Convert.ToInt64(text.Substring(2), 16);
                if (k == 'b') return Convert.ToInt64(text.Substring(2), 2);
                if (k == 'o') return Convert.ToInt64(text.Substring(2), 8);
            }
            return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is FormatException || e is OverflowException || e is ArgumentException)
        {
            return 0;
        }
    }

    private Statement ParseVariable(bool isConst)
    {
        Next(); // const | let | var
        var first = ParseOneVariable(isConst);
        if (!IsP(","))
        {
            EatSemicolon();
            return first;
        }
        // `declare const a: A, b: B;` declares several names; the group is flattened by the symbol binder.
        var group = new VariableGroup();
        group.Variables.Add(first);
        while (TryP(",")) group.Variables.Add(ParseOneVariable(isConst));
        EatSemicolon();
        return group;
    }

    private VariableDeclaration ParseOneVariable(bool isConst)
    {
        var d = new VariableDeclaration { Const = isConst };
        if (IsP("{") || IsP("["))
        {
            SkipBalanced();
            d.Name = "_destructured";
        }
        else d.Name = ExpectIdentifier();
        if (TryP(":")) d.Type = ParseType();
        if (TryP("=")) SkipExpression();
        _declarations++;
        return d;
    }

    private FunctionDeclaration ParseFunction()
    {
        ExpectId("function");
        TryP("*");
        var f = new FunctionDeclaration();
        f.Name = Cur.Kind == TokenKind.Identifier ? Next().Text : "default";
        if (IsP("<")) f.TypeParameters = ParseTypeParameters();
        f.Parameters = ParseParameters();
        if (TryP(":")) f.Return = ParseReturnType();
        EatSemicolon();
        _declarations++;
        return f;
    }

    private ModuleDeclaration ParseModule()
    {
        Next(); // namespace | module
        var m = new ModuleDeclaration();
        if (Cur.Kind == TokenKind.String)
        {
            m.Name = Next().Text;
            m.IsStringName = true;
        }
        else
        {
            var parts = new List<string> { ExpectIdentifier() };
            while (TryP(".")) parts.Add(ExpectIdentifier());
            m.Name = string.Join(".", parts);
        }
        if (IsP("{")) ParseModuleBody(m);
        else EatSemicolon(); // `declare module "x";` shorthand ambient module
        _declarations++;
        return m;
    }

    private void ParseModuleBody(ModuleDeclaration m)
    {
        ExpectP("{");
        while (!IsP("}"))
        {
            if (Cur.Kind == TokenKind.End) throw Error("Expected '}'");
            var s = ParseStatement();
            if (s != null) m.Body.Add(s);
        }
        ExpectP("}");
    }

    private void SkipExpression()
    {
        int depth = 0;
        Token? prev = null;
        while (Cur.Kind != TokenKind.End)
        {
            if (depth == 0)
            {
                if (IsP(";") || IsP(",") || IsP("}") || IsP(")") || IsP("]")) return;
                if (prev != null && Cur.NewLineBefore && !(prev.Kind == TokenKind.Punct && "=+-*/%|&^<>?:.,(!~".IndexOf(prev.Text[0]) >= 0)) return;
            }
            if (IsP("{") || IsP("(") || IsP("[")) depth++;
            else if (IsP("}") || IsP(")") || IsP("]")) depth--;
            prev = Next();
        }
    }

    // ---- Members ----

    private void ParseMembers(List<Member> members, bool isClass)
    {
        while (!IsP("}"))
        {
            if (Cur.Kind == TokenKind.End) throw Error("Expected '}'");
            if (TryP(";") || TryP(",")) continue;
            var m = ParseMember(isClass);
            if (m != null) members.Add(m);
            if (!TryP(";")) TryP(",");
        }
        ExpectP("}");
    }

    private static bool StartsMemberName(Token t) =>
        t.Kind == TokenKind.Identifier || t.Kind == TokenKind.String || t.Kind == TokenKind.Number || t.Kind == TokenKind.BigInt
        || t.Kind == TokenKind.Punct && (t.Text == "[" || t.Text == "*");

    private Member? ParseMember(bool isClass)
    {
        var m = new Member { Line = Cur.Line, Doc = Cur.Doc };
        if (isClass && IsId("static") && PeekTok().Is("{"))
        {
            Next();
            SkipBalanced();
            return null;
        }
        // Modifiers.
        while (Cur.Kind == TokenKind.Identifier)
        {
            string t = Cur.Text;
            bool isModifier = t == "public" || t == "private" || t == "protected" || t == "static" || t == "abstract"
                || t == "readonly" || t == "declare" || t == "override" || t == "accessor" || t == "async";
            if (!isModifier) break;
            var nx = PeekTok();
            if (!StartsMemberName(nx) || nx.NewLineBefore && !isClass && false) break;
            if (nx.Kind == TokenKind.Identifier && nx.Text == "as" && false) break;
            Next();
            switch (t)
            {
                case "static": m.Static = true; break;
                case "abstract": m.Abstract = true; break;
                case "readonly": m.ReadOnly = true; break;
                case "public": case "private": case "protected": m.Accessibility = t; break;
            }
        }
        if (isClass && m.Static && IsP("{"))
        {
            SkipBalanced();
            return null;
        }
        // Accessors.
        if ((IsId("get") || IsId("set")) && StartsMemberName(PeekTok()) && !PeekTok().Is("*"))
        {
            bool getter = Cur.Text == "get";
            Next();
            m.Kind = getter ? MemberKind.Getter : MemberKind.Setter;
            ParseMemberName(m);
            m.TypeParameters = IsP("<") ? ParseTypeParameters() : m.TypeParameters;
            m.Parameters = ParseParameters();
            if (TryP(":")) m.Type = ParseReturnType();
            return m;
        }
        if (TryP("*"))
        {
            // generator method: treat as a method
        }
        if (IsP("(") || IsP("<"))
        {
            m.Kind = MemberKind.CallSignature;
            if (IsP("<")) m.TypeParameters = ParseTypeParameters();
            m.Parameters = ParseParameters();
            if (TryP(":")) m.Type = ParseReturnType();
            return m;
        }
        if (IsId("new") && (PeekTok().Is("(") || PeekTok().Is("<")) && !isClass)
        {
            Next();
            m.Kind = MemberKind.ConstructSignature;
            if (IsP("<")) m.TypeParameters = ParseTypeParameters();
            m.Parameters = ParseParameters();
            if (TryP(":")) m.Type = ParseReturnType();
            return m;
        }
        if (isClass && IsId("constructor") && (PeekTok().Is("(") || PeekTok().Is("<")))
        {
            Next();
            m.Kind = MemberKind.Constructor;
            if (IsP("<")) m.TypeParameters = ParseTypeParameters();
            m.Parameters = ParseParameters();
            if (TryP(":")) m.Type = ParseReturnType();
            return m;
        }
        // Index signature: [key: string]: T  (readonly handled above)
        if (IsP("[") && PeekTok().Kind == TokenKind.Identifier && PeekTok(2).Is(":"))
        {
            Next();
            var p = new Parameter { Name = Next().Text };
            ExpectP(":");
            p.Type = ParseType();
            ExpectP("]");
            m.Kind = MemberKind.Index;
            m.IndexParameter = p;
            if (TryP(":")) m.Type = ParseType();
            return m;
        }
        ParseMemberName(m);
        if (TryP("?")) m.Optional = true;
        else if (IsP("!")) Next();
        if (IsP("(") || IsP("<"))
        {
            m.Kind = MemberKind.Method;
            if (IsP("<")) m.TypeParameters = ParseTypeParameters();
            m.Parameters = ParseParameters();
            if (TryP(":")) m.Type = ParseReturnType();
            return m;
        }
        m.Kind = MemberKind.Property;
        if (TryP(":")) m.Type = ParseType();
        if (TryP("=")) SkipExpression();
        return m;
    }

    private void ParseMemberName(Member m)
    {
        if (Cur.Kind == TokenKind.Identifier || Cur.Kind == TokenKind.String || Cur.Kind == TokenKind.Number || Cur.Kind == TokenKind.BigInt)
        {
            m.Name = Next().Text;
            return;
        }
        if (IsP("["))
        {
            var sb = new StringBuilder();
            int depth = 0;
            do
            {
                if (Cur.Kind == TokenKind.End) throw Error("Unbalanced '['");
                if (IsP("[")) depth++;
                else if (IsP("]")) depth--;
                sb.Append(Cur.Kind == TokenKind.String ? "\"" + Cur.Text + "\"" : Cur.Text);
                Next();
            } while (depth > 0);
            m.Name = sb.ToString();
            m.Computed = true;
            return;
        }
        throw Error("Expected a member name");
    }

    // ---- Type parameters and parameters ----

    private List<TypeParameter> ParseTypeParameters()
    {
        var list = new List<TypeParameter>();
        ExpectP("<");
        while (!IsP(">"))
        {
            var p = new TypeParameter();
            while ((IsId("const") || IsId("in") || IsId("out")) && PeekTok().Kind == TokenKind.Identifier)
            {
                p.Modifiers += Next().Text + " ";
            }
            p.Name = ExpectIdentifier();
            if (TryId("extends")) p.Constraint = ParseType();
            if (TryP("=")) p.Default = ParseType();
            list.Add(p);
            if (!TryP(",")) break;
        }
        ExpectP(">");
        return list;
    }

    private List<TsType> ParseTypeArguments()
    {
        var list = new List<TsType>();
        ExpectP("<");
        while (!IsP(">"))
        {
            list.Add(ParseType());
            if (!TryP(",")) break;
        }
        ExpectP(">");
        return list;
    }

    private List<Parameter> ParseParameters()
    {
        var list = new List<Parameter>();
        ExpectP("(");
        while (!IsP(")"))
        {
            var p = new Parameter();
            // Decorators do not occur in declaration files. Parameter-property modifiers do, in constructors.
            while ((IsId("public") || IsId("private") || IsId("protected") || IsId("readonly") || IsId("override")) && (PeekTok().Kind == TokenKind.Identifier || PeekTok().Is("{") || PeekTok().Is("[")))
                Next();
            if (TryP("...")) p.Rest = true;
            if (IsP("{") || IsP("["))
            {
                SkipBalanced();
                p.Name = "_arg" + list.Count.ToString(CultureInfo.InvariantCulture);
            }
            else if (Cur.Kind == TokenKind.Identifier) p.Name = Next().Text;
            else throw Error("Expected a parameter name");
            if (TryP("?")) p.Optional = true;
            if (TryP(":")) p.Type = ParseType();
            if (TryP("=")) SkipExpression();
            list.Add(p);
            if (!TryP(",")) break;
        }
        ExpectP(")");
        return list;
    }

    private TsType ParseReturnType()
    {
        // Type predicates: `x is T`, `asserts x`, `asserts x is T`, `this is T`.
        if (IsId("asserts") && (PeekTok().Kind == TokenKind.Identifier) && !PeekTok().NewLineBefore && !PeekTok().Is("is"))
        {
            Next();
            var pr = new TypePredicate { Asserts = true, Parameter = Next().Text };
            if (TryId("is")) pr.Type = ParseType();
            return pr;
        }
        if (Cur.Kind == TokenKind.Identifier && PeekTok().Is("is") && PeekTok().Kind == TokenKind.Identifier && !PeekTok().NewLineBefore)
        {
            var pr = new TypePredicate { Parameter = Next().Text };
            Next();
            pr.Type = ParseType();
            return pr;
        }
        return ParseType();
    }

    // ---- Types ----

    private TsType ParseType()
    {
        Enter();
        try { return ParseTypeCore(); }
        finally { Leave(); }
    }

    private TsType ParseTypeCore()
    {
        // Function and constructor types bind loosest.
        if (IsP("<")) return ParseFunctionType(false, false);
        if (IsP("("))
        {
            var fn = TryParseFunctionType();
            if (fn != null) return fn;
        }
        if (IsId("new") && (PeekTok().Is("(") || PeekTok().Is("<"))) return ParseFunctionType(true, false);
        if (IsId("abstract") && PeekTok().Is("new")) { Next(); return ParseFunctionType(true, true); }

        var check = ParseUnion();
        if (!_noConditional && IsId("extends") && !Cur.NewLineBefore)
        {
            Next();
            bool saved = _noConditional;
            _noConditional = true;
            TsType ext;
            try { ext = ParseType(); }
            finally { _noConditional = saved; }
            ExpectP("?");
            bool s2 = _noConditional;
            _noConditional = false;
            try
            {
                var t = ParseType();
                ExpectP(":");
                var f = ParseType();
                return new ConditionalType { Check = check, Extends = ext, True = t, False = f };
            }
            finally { _noConditional = s2; }
        }
        return check;
    }

    private FunctionType? TryParseFunctionType()
    {
        // `(` starts either a function type or a parenthesised type; try the function reading first.
        var n1 = PeekTok();
        bool obviouslyFunction = n1.Is(")") || n1.Is("...") || n1.Kind == TokenKind.Identifier && (PeekTok(2).Is(":") || PeekTok(2).Is("?") && (PeekTok(3).Is(":") || PeekTok(3).Is(",") || PeekTok(3).Is(")")) || PeekTok(2).Is(","));
        bool obviouslyParen = n1.Kind == TokenKind.Identifier && (n1.Text == "keyof" || n1.Text == "typeof" || n1.Text == "unique" || n1.Text == "infer" || n1.Text == "readonly") && !PeekTok(2).Is(":") && !PeekTok(2).Is(",") && !PeekTok(2).Is(")");
        if (obviouslyParen) return null;
        int save = _i;
        int depth = _depth;
        try
        {
            return ParseFunctionType(false, false);
        }
        catch (ParseError) when (!obviouslyFunction)
        {
            _i = save;
            _depth = depth;
            return null;
        }
    }

    private FunctionType ParseFunctionType(bool isConstructor, bool isAbstract)
    {
        var f = new FunctionType { IsConstructor = isConstructor, IsAbstract = isAbstract };
        if (isConstructor) ExpectId("new");
        if (IsP("<")) f.TypeParameters = ParseTypeParameters();
        f.Parameters = ParseParameters();
        // `this` parameter is not a real parameter.
        if (f.Parameters.Count > 0 && f.Parameters[0].Name == "this")
        {
            f.ThisType = f.Parameters[0].Type;
            f.Parameters.RemoveAt(0);
        }
        ExpectP("=>");
        bool saved = _noConditional;
        _noConditional = false;
        try { f.Return = ParseReturnType(); }
        finally { _noConditional = saved; }
        return f;
    }

    private TsType ParseUnion()
    {
        bool leading = TryP("|");
        var first = ParseIntersection();
        if (!IsP("|") && !leading) return first;
        var u = new UnionType();
        u.Types.Add(first);
        while (TryP("|")) u.Types.Add(ParseIntersection());
        return u.Types.Count == 1 ? u.Types[0] : u;
    }

    private TsType ParseIntersection()
    {
        bool leading = TryP("&");
        var first = ParseTypeOperator();
        if (!IsP("&") && !leading) return first;
        var x = new IntersectionType();
        x.Types.Add(first);
        while (TryP("&")) x.Types.Add(ParseTypeOperator());
        return x.Types.Count == 1 ? x.Types[0] : x;
    }

    private TsType ParseTypeOperator()
    {
        if (Cur.Kind == TokenKind.Identifier)
        {
            string t = Cur.Text;
            if ((t == "keyof" || t == "unique" || t == "readonly") && StartsTypeOperand(PeekTok()))
            {
                Next();
                var operand = ParseTypeOperator();
                if (t == "readonly")
                {
                    if (operand is ArrayType at) { at.ReadOnly = true; return at; }
                    if (operand is TupleType tt) { tt.ReadOnly = true; return tt; }
                }
                return new TypeOperator { Operator = t, Type = operand };
            }
            if (t == "infer" && PeekTok().Kind == TokenKind.Identifier)
            {
                Next();
                var inf = new InferType { Name = Next().Text };
                if (IsId("extends"))
                {
                    int save = _i;
                    int depth = _depth;
                    bool saved = _noConditional;
                    try
                    {
                        Next();
                        _noConditional = true;
                        var c = ParseType();
                        if (IsP("?") && !saved) { _i = save; _depth = depth; }
                        else inf.Constraint = c;
                    }
                    catch (ParseError) { _i = save; _depth = depth; }
                    finally { _noConditional = saved; }
                }
                return inf;
            }
        }
        return ParsePostfix();
    }

    private static bool StartsTypeOperand(Token t) =>
        t.Kind != TokenKind.End && !(t.Kind == TokenKind.Punct && (t.Text == ")" || t.Text == "," || t.Text == ";" || t.Text == ">" || t.Text == "]" || t.Text == "}" || t.Text == "=" || t.Text == ":" || t.Text == "|" || t.Text == "&" || t.Text == "?" || t.Text == "=>" || t.Text == "." ))
        && !(t.Kind == TokenKind.Identifier && t.Text == "extends" && false);

    private TsType ParsePostfix()
    {
        var t = ParsePrimary();
        while (IsP("[") && !Cur.NewLineBefore)
        {
            Next();
            if (TryP("]")) { t = new ArrayType { Element = t }; continue; }
            var idx = ParseType();
            ExpectP("]");
            t = new IndexedAccessType { Object = t, Index = idx };
        }
        return t;
    }

    private static readonly HashSet<string> KeywordTypes = new HashSet<string>
    {
        "string", "number", "boolean", "bigint", "symbol", "object", "any", "unknown", "never", "void", "undefined", "null", "intrinsic",
    };

    private TsType ParsePrimary()
    {
        var tok = Cur;
        switch (tok.Kind)
        {
            case TokenKind.String: Next(); return new LiteralType { Kind = "string", Value = tok.Text };
            case TokenKind.Number: Next(); return new LiteralType { Kind = "number", Value = tok.Text };
            case TokenKind.BigInt: Next(); return new LiteralType { Kind = "bigint", Value = tok.Text };
            case TokenKind.Template: Next(); return new TemplateLiteralType { Raw = tok.Text };
            case TokenKind.Punct:
                if (tok.Text == "-" && (PeekTok().Kind == TokenKind.Number || PeekTok().Kind == TokenKind.BigInt))
                {
                    Next();
                    var n = Next();
                    return new LiteralType { Kind = n.Kind == TokenKind.Number ? "number" : "bigint", Value = "-" + n.Text };
                }
                if (tok.Text == "(")
                {
                    Next();
                    bool saved = _noConditional;
                    _noConditional = false;
                    TsType inner;
                    try { inner = ParseType(); }
                    finally { _noConditional = saved; }
                    ExpectP(")");
                    return inner;
                }
                if (tok.Text == "{") return ParseObjectOrMapped();
                if (tok.Text == "[") return ParseTuple();
                throw Error("Expected a type");
            case TokenKind.Identifier: return ParseIdentifierType();
            default: throw Error("Expected a type");
        }
    }

    private TsType ParseIdentifierType()
    {
        string text = Cur.Text;
        if (text == "true" || text == "false") { Next(); return new LiteralType { Kind = "boolean", Value = text }; }
        if (text == "this") { Next(); return new ThisTypeNode(); }
        if (text == "typeof")
        {
            Next();
            var q = new TypeQuery();
            if (IsId("import") && PeekTok().Is("("))
            {
                q.Import = ParseImportType(true);
                return q;
            }
            q.Name.Add(ExpectIdentifier());
            while (IsP(".") && PeekTok().Kind == TokenKind.Identifier) { Next(); q.Name.Add(Next().Text); }
            if (IsP("<") && !Cur.NewLineBefore) q.Arguments = ParseTypeArguments();
            return q;
        }
        if (text == "import" && PeekTok().Is("(")) return ParseImportType(false);
        if (KeywordTypes.Contains(text) && !PeekTok().Is("."))
        {
            Next();
            return new KeywordType { Name = text };
        }
        var r = new TypeReference();
        r.Name.Add(Next().Text);
        while (IsP(".") && PeekTok().Kind == TokenKind.Identifier) { Next(); r.Name.Add(Next().Text); }
        if (IsP("<") && !Cur.NewLineBefore) r.Arguments = ParseTypeArguments();
        return r;
    }

    private ImportType ParseImportType(bool afterTypeof)
    {
        ExpectId("import");
        ExpectP("(");
        var it = new ImportType { Specifier = ExpectString() };
        if (TryP(","))
        {
            // import attributes: { with: { "resolution-mode": "import" } }
            if (IsP("{")) SkipBalanced();
            TryP(",");
        }
        ExpectP(")");
        while (IsP(".") && PeekTok().Kind == TokenKind.Identifier) { Next(); it.Qualifier.Add(Next().Text); }
        if (IsP("<") && !Cur.NewLineBefore) it.Arguments = ParseTypeArguments();
        return it;
    }

    private TupleType ParseTuple()
    {
        ExpectP("[");
        var t = new TupleType();
        while (!IsP("]"))
        {
            var e = new TupleElement();
            if (TryP("...")) e.Rest = true;
            // Named member: `name: T` or `name?: T`.
            if (Cur.Kind == TokenKind.Identifier && (PeekTok().Is(":") || PeekTok().Is("?") && PeekTok(2).Is(":")))
            {
                e.Name = Next().Text;
                if (TryP("?")) e.Optional = true;
                ExpectP(":");
                e.Type = ParseType();
            }
            else
            {
                e.Type = ParseType();
                if (TryP("?")) e.Optional = true;
            }
            t.Elements.Add(e);
            if (!TryP(",")) break;
        }
        ExpectP("]");
        return t;
    }

    private TsType ParseObjectOrMapped()
    {
        // `{ [K in keyof T]: ... }`, `{ readonly [K in ...]: }`, `{ +readonly [K in ...]-?: }`
        int p = 1;
        var t = PeekTok(p);
        if (t.Is("+") || t.Is("-")) p++;
        if (PeekTok(p).Is("readonly") && PeekTok(p).Kind == TokenKind.Identifier) p++;
        bool mapped = PeekTok(p).Is("[") && PeekTok(p + 1).Kind == TokenKind.Identifier && PeekTok(p + 2).Kind == TokenKind.Identifier && PeekTok(p + 2).Text == "in";
        if (!mapped)
        {
            ExpectP("{");
            var o = new ObjectType();
            ParseMembers(o.Members, false);
            return o;
        }
        ExpectP("{");
        var m = new MappedType();
        if (IsP("+") || IsP("-")) m.ReadonlyModifier = Next().Text;
        if (IsId("readonly"))
        {
            Next();
            if (m.ReadonlyModifier == "") m.ReadonlyModifier = "+";
        }
        ExpectP("[");
        m.ParameterName = ExpectIdentifier();
        ExpectId("in");
        m.Constraint = ParseType();
        if (TryId("as")) m.NameType = ParseType();
        ExpectP("]");
        if (IsP("+") || IsP("-"))
        {
            m.OptionalModifier = Next().Text;
            ExpectP("?");
        }
        else if (TryP("?")) m.OptionalModifier = "+";
        if (TryP(":")) m.Value = ParseType();
        TryP(";");
        TryP(",");
        ExpectP("}");
        return m;
    }
}

/// <summary>Several variable declarators from one statement (<c>declare const a: A, b: B;</c>).</summary>
internal sealed class VariableGroup : Statement
{
    public List<Statement> Variables = new List<Statement>();
}
