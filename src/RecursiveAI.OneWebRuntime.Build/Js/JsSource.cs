using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneEcma.Syntax;

namespace RecursiveAI.OneWebRuntime.Build.Js;

/// <summary>Parses package sources with OneEcma's parser and classifies them as ES modules or CommonJS/scripts.</summary>
internal static class JsSource
{
    /// <summary>The result of a parse: the tree, and whether it was parsed as a module.</summary>
    public sealed record Parsed(ParseResult Result, bool IsModule, string Text);

    /// <summary>
    /// Parses <paramref name="text"/>. A <c>.mjs</c> file, or a <c>.js</c> file that has import/export declarations or <c>import.meta</c>, is a module;
    /// a <c>.cjs</c> file, and a <c>.js</c> file without module syntax, is parsed as a script that may <c>return</c> at the top level (the CommonJS wrapper allows it).
    /// Returns null when neither goal parses.
    /// </summary>
    public static Parsed? Parse(string text, string fileName, string? packageType)
    {
        bool mjs = fileName.EndsWith(".mjs", StringComparison.Ordinal);
        bool cjs = fileName.EndsWith(".cjs", StringComparison.Ordinal);
        ParseResult? module = null;
        if (!cjs)
        {
            module = JsParser.Parse(text, new ParseOptions { Goal = ParseGoal.Module, FileName = fileName, MaxDepth = 4096 });
            if (!module.HasErrors && (mjs || packageType == "module" || HasModuleSyntax(module, text)))
            {
                return new Parsed(module, true, text);
            }

            if (mjs)
            {
                return null;
            }
        }

        ParseResult script = JsParser.Parse(text, new ParseOptions { Goal = ParseGoal.Script, FileName = fileName, AllowReturnOutsideFunction = true, MaxDepth = 4096 });
        if (!script.HasErrors)
        {
            return new Parsed(script, false, text);
        }

        if (module is not null && !module.HasErrors)
        {
            return new Parsed(module, true, text);
        }

        return null;
    }

    private static bool HasModuleSyntax(ParseResult r, string text)
    {
        foreach (Node n in r.Program.Body)
        {
            if (n.Kind is NodeKind.ImportDeclaration or NodeKind.ExportNamedDeclaration or NodeKind.ExportDefaultDeclaration or NodeKind.ExportAllDeclaration)
            {
                return true;
            }
        }

        if (text.Contains("import.meta", StringComparison.Ordinal))
        {
            bool found = false;
            AstWalker.Walk(r.Program, n =>
            {
                if (n is MetaProperty { Meta: "import" })
                {
                    found = true;
                }

                return !found;
            });
            return found;
        }

        return false;
    }

    /// <summary>The 1-based line of an offset.</summary>
    public static int Line(ParseResult r, int offset) => r.Source.GetPosition(Math.Clamp(offset, 0, Math.Max(0, r.Source.Text.Length - 1))).Line;
}

/// <summary>
/// Replaces <c>process.env.NODE_ENV</c> with its build-time value and removes the branches it makes dead, so a package's
/// <c>if (process.env.NODE_ENV === 'production') require('./prod.js') else require('./dev.js')</c> loads one file.
/// </summary>
internal static class EnvFolder
{
    public const string Needle = "process.env.NODE_ENV";

    /// <summary>Returns the source with the environment folded in; unchanged text when it has no occurrence or does not parse.</summary>
    public static string Apply(string text, string fileName, string environment)
    {
        if (!text.Contains(Needle, StringComparison.Ordinal))
        {
            return text;
        }

        // Folding an outer branch exposes inner ones: repeat until nothing changes.
        for (int pass = 0; pass < 12; pass++)
        {
            JsSource.Parsed? p = JsSource.Parse(text, fileName, null);
            if (p is null)
            {
                return text;
            }

            var edits = new TextEdits();
            string current = text;
            ParseResult r = p.Result;
            AstWalker.Walk(r.Program, n => Visit(n, current, environment, edits));
            if (edits.Count == 0)
            {
                return text;
            }

            text = edits.Apply(text);
        }

        return text;
    }

    private static bool Visit(Node n, string src, string env, TextEdits edits)
    {
        switch (n)
        {
            case FunctionNode f when AstWalker.Declares(f, ["process"]):
                return false;
            case IfStatement i when TryBool(i.Test, env) is bool b:
                edits.Replace(i.Start, i.End, b ? src[i.Consequent.Start..i.Consequent.End] : i.Alternate is null ? ";" : src[i.Alternate.Start..i.Alternate.End]);
                return false;
            case ConditionalExpression c when TryBool(c.Test, env) is bool b:
                Expression branch = b ? c.Consequent : c.Alternate;
                edits.Replace(c.Start, EndOf(c, src), "(" + src[branch.Start..EndOf(branch, src)] + ")");
                return false;
            case LogicalExpression { Operator: LogicalOp.And } l when TryBool(l.Left, env) is bool b:
                edits.Replace(l.Start, EndOf(l, src), b ? "(" + src[l.Right.Start..EndOf(l.Right, src)] + ")" : "false");
                return false;
            case LogicalExpression { Operator: LogicalOp.Or } l when TryBool(l.Left, env) is bool b:
                edits.Replace(l.Start, EndOf(l, src), b ? "true" : "(" + src[l.Right.Start..EndOf(l.Right, src)] + ")");
                return false;
            case MemberExpression m when IsEnvMember(m):
                edits.Replace(m.Start, m.End, "\"" + env + "\"");
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// Where an expression really ends. The parser's range of a node stops before the parenthesis that closes a parenthesized operand at its right edge
    /// (<c>a &amp;&amp; (b)</c> ends at <c>b</c>), so a rewrite that replaces or copies the range must take those parentheses too.
    /// </summary>
    private static int EndOf(Node n, string src)
    {
        int closing = 0;
        Node? cur = n;
        while (RightOperand(cur) is { } child)
        {
            if (child.IsParenthesized)
            {
                closing++;
            }

            cur = child;
        }

        int end = n.End;
        while (closing > 0)
        {
            int at = end;
            while (at < src.Length && char.IsWhiteSpace(src[at]))
            {
                at++;
            }

            if (at >= src.Length || src[at] != ')')
            {
                break;
            }

            end = at + 1;
            closing--;
        }

        return end;
    }

    private static Expression? RightOperand(Node? n) => n switch
    {
        UnaryExpression u => u.Argument,
        BinaryExpression b => b.Right,
        LogicalExpression l => l.Right,
        ConditionalExpression c => c.Alternate,
        _ => null,
    };

    internal static bool IsEnvMember(Node n) =>
        n is MemberExpression { Computed: false, Property: Identifier { Name: "NODE_ENV" }, Object: MemberExpression { Computed: false, Property: Identifier { Name: "env" }, Object: Identifier { Name: "process" } } };

    private static bool? TryBool(Expression e, string env)
    {
        switch (e)
        {
            case BooleanLiteral bl:
                return bl.Value;
            case BinaryExpression { Operator: BinaryOp.StrictEqual or BinaryOp.Equal or BinaryOp.StrictNotEqual or BinaryOp.NotEqual } b:
                string? value = null;
                if (IsEnvMember(b.Left) && b.Right is StringLiteral rs)
                {
                    value = rs.Value;
                }
                else if (IsEnvMember(b.Right) && b.Left is StringLiteral ls)
                {
                    value = ls.Value;
                }

                if (value is null)
                {
                    return null;
                }

                bool eq = string.Equals(value, env, StringComparison.Ordinal);
                return b.Operator is BinaryOp.StrictEqual or BinaryOp.Equal ? eq : !eq;
            case UnaryExpression { Operator: UnaryOp.Not } u:
                return TryBool(u.Argument, env) is bool inner ? !inner : null;
            case LogicalExpression { Operator: LogicalOp.And } a:
                bool? l = TryBool(a.Left, env), r = TryBool(a.Right, env);
                return l == false ? false : l == true ? r : null;
            case LogicalExpression { Operator: LogicalOp.Or } o:
                bool? ol = TryBool(o.Left, env), or = TryBool(o.Right, env);
                return ol == true ? true : ol == false ? or : null;
            default:
                return IsEnvMember(e) ? env.Length > 0 : null;
        }
    }
}
