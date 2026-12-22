using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Dom;

// The grammar of XML Path Language 1.0: tokens (§3.7) and expressions (§2, §3). Expressions come from page script, so length and
// nesting are bounded and a bad expression is the DOM's SyntaxError.

internal enum XAxis
{
    Child,
    Descendant,
    Parent,
    Ancestor,
    FollowingSibling,
    PrecedingSibling,
    Following,
    Preceding,
    Attribute,
    Namespace,
    Self,
    DescendantOrSelf,
    AncestorOrSelf,
}

internal enum XTest
{
    Name,
    AnyName,
    AnyInNamespace,
    Node,
    Text,
    Comment,
    ProcessingInstruction,
}

internal abstract class XExpr;

internal sealed class XNumber(double value) : XExpr
{
    internal double Value { get; } = value;
}

internal sealed class XLiteral(string value) : XExpr
{
    internal string Value { get; } = value;
}

internal sealed class XBinary(string op, XExpr left, XExpr right) : XExpr
{
    internal string Op { get; } = op;
    internal XExpr Left { get; } = left;
    internal XExpr Right { get; } = right;
}

internal sealed class XNegate(XExpr operand) : XExpr
{
    internal XExpr Operand { get; } = operand;
}

internal sealed class XCall(string name, List<XExpr> arguments) : XExpr
{
    internal string Name { get; } = name;
    internal List<XExpr> Arguments { get; } = arguments;
}

internal sealed class XFilter(XExpr primary, List<XExpr> predicates) : XExpr
{
    internal XExpr Primary { get; } = primary;
    internal List<XExpr> Predicates { get; } = predicates;
}

// A location path: from the context node, from the root, or from the node set a filter expression gives.
internal sealed class XPathOf(XExpr? start, bool absolute, List<XStep> steps) : XExpr
{
    internal XExpr? Start { get; } = start;
    internal bool Absolute { get; } = absolute;
    internal List<XStep> Steps { get; } = steps;
}

internal sealed class XStep(XAxis axis, XTest test, string? @namespace, string name, List<XExpr> predicates)
{
    internal XAxis Axis { get; } = axis;
    internal XTest Test { get; } = test;
    internal string? Namespace { get; } = @namespace;
    internal string Name { get; } = name;
    internal List<XExpr> Predicates { get; } = predicates;
}

internal sealed class XPathParser
{
    private const int MaxLength = 64 * 1024;
    private const int MaxDepth = 128;
    private const int MaxTerms = 2048;

    private readonly string _source;
    private readonly Func<string, string> _resolve;
    private readonly List<(string Kind, string Text)> _tokens = [];
    private int _next;
    private int _depth;
    private int _terms;

    private XPathParser(string source, Func<string, string> resolve)
    {
        _source = source;
        _resolve = resolve;
    }

    /// <summary>Parses an expression. <paramref name="resolve"/> maps a prefix to its namespace, throwing when it has none.</summary>
    internal static XExpr Parse(string source, Func<string, string> resolve)
    {
        if (source.Length > MaxLength)
        {
            throw WebErrors.Dom("The XPath expression is too long.", "SyntaxError");
        }
        var parser = new XPathParser(source, resolve);
        parser.Tokenize();
        XExpr e = parser.Expression();
        if (parser.Peek.Kind != "end")
        {
            throw parser.Error();
        }
        return e;
    }

    private Exception Error() => WebErrors.Dom("'" + _source + "' is not a valid XPath expression.", "SyntaxError");

    private static bool IsNameStart(char c) => char.IsLetter(c) || c == '_' || c > 0x7F && !char.IsWhiteSpace(c);

    private static bool IsNameChar(char c) => IsNameStart(c) || char.IsDigit(c) || c is '.' or '-';

    // Kinds: "op" (operators and punctuation), "name", "literal", "number", "var", "end".
    private void Tokenize()
    {
        string s = _source;
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                i++;
                continue;
            }
            // §3.7: after an operand, "*" multiplies and a name is an operator name.
            bool afterOperand = _tokens.Count > 0 && _tokens[^1] is var (kind, text) &&
                (kind is "name" or "literal" or "number" or "var" || text is ")" or "]" or "." or ".." or "star");
            int start = i;
            if (c is '"' or '\'')
            {
                int end = s.IndexOf(c, i + 1);
                if (end < 0)
                {
                    throw Error();
                }
                _tokens.Add(("literal", s[(i + 1)..end]));
                i = end + 1;
            }
            else if (char.IsAsciiDigit(c) || c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
            {
                while (i < s.Length && char.IsAsciiDigit(s[i]))
                {
                    i++;
                }
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    while (i < s.Length && char.IsAsciiDigit(s[i]))
                    {
                        i++;
                    }
                }
                _tokens.Add(("number", s[start..i]));
            }
            else if (IsNameStart(c))
            {
                i = SkipName(i);
                if (i + 1 < s.Length && s[i] == ':' && s[i + 1] != ':')
                {
                    if (s[i + 1] == '*')
                    {
                        i += 2;
                    }
                    else if (IsNameStart(s[i + 1]))
                    {
                        i = SkipName(i + 1);
                    }
                    else
                    {
                        throw Error();
                    }
                }
                string name = s[start..i];
                bool isOperator = afterOperand && name is "and" or "or" or "mod" or "div";
                _tokens.Add((isOperator ? "op" : "name", name));
            }
            else if (c == '$')
            {
                i = SkipName(i + 1);
                _tokens.Add(("var", s[start..i]));
            }
            else if (c == '*')
            {
                // "star" is the name test; "*" the operator.
                _tokens.Add(("op", afterOperand ? "*" : "star"));
                i++;
            }
            else
            {
                string two = i + 1 < s.Length ? s.Substring(i, 2) : "";
                if (two is "//" or "::" or "!=" or "<=" or ">=" or "..")
                {
                    _tokens.Add(("op", two));
                    i += 2;
                }
                else if (c is '(' or ')' or '[' or ']' or '.' or '@' or ',' or '/' or '|' or '+' or '-' or '=' or '<' or '>')
                {
                    _tokens.Add(("op", c.ToString()));
                    i++;
                }
                else
                {
                    throw Error();
                }
            }
        }
        _tokens.Add(("end", ""));
    }

    private int SkipName(int i)
    {
        while (i < _source.Length && IsNameChar(_source[i]))
        {
            i++;
        }
        return i;
    }

    private (string Kind, string Text) Peek => _tokens[_next];

    private bool Is(string op) => Peek.Kind == "op" && Peek.Text == op;

    private bool Take(string op)
    {
        if (!Is(op))
        {
            return false;
        }
        _next++;
        return true;
    }

    private void Expect(string op)
    {
        if (!Take(op))
        {
            throw Error();
        }
    }

    // Binary operators from the loosest to the tightest (§3.4, §3.5).
    private static readonly string[][] s_precedence =
        [["or"], ["and"], ["=", "!="], ["<", "<=", ">", ">="], ["+", "-"], ["*", "div", "mod"]];

    private XExpr Expression()
    {
        Enter();
        XExpr e = Binary(0);
        _depth--;
        return e;
    }

    // Also bounds how deep the tree can get through long operator chains, which evaluation walks recursively.
    private void Enter()
    {
        if (++_depth > MaxDepth)
        {
            throw Error();
        }
    }

    private void Count()
    {
        if (++_terms > MaxTerms)
        {
            throw Error();
        }
    }

    private XExpr Binary(int level)
    {
        if (level == s_precedence.Length)
        {
            return Unary();
        }
        XExpr left = Binary(level + 1);
        while (Peek.Kind == "op" && Array.IndexOf(s_precedence[level], Peek.Text) >= 0)
        {
            Count();
            string op = _tokens[_next++].Text;
            left = new XBinary(op, left, Binary(level + 1));
        }
        return left;
    }

    private XExpr Unary()
    {
        if (Take("-"))
        {
            Enter();
            var negated = new XNegate(Unary());
            _depth--;
            return negated;
        }
        XExpr left = Path();
        while (Take("|"))
        {
            Count();
            left = new XBinary("|", left, Path());
        }
        return left;
    }

    private XExpr Path()
    {
        (string kind, string text) = Peek;
        bool primary = kind is "literal" or "number" or "var" || Is("(") ||
            kind == "name" && _tokens[_next + 1] is ("op", "(") && text is not ("node" or "text" or "comment" or "processing-instruction");
        var steps = new List<XStep>();
        if (primary)
        {
            XExpr e = Primary();
            var predicates = Predicates();
            if (predicates.Count > 0)
            {
                e = new XFilter(e, predicates);
            }
            if (!Is("/") && !Is("//"))
            {
                return e;
            }
            Steps(steps, separatorFirst: true);
            return new XPathOf(e, false, steps);
        }
        if (Is("/") || Is("//"))
        {
            // "/" alone is the root.
            if (Is("/") && !StartsStep(_tokens[_next + 1]))
            {
                _next++;
                return new XPathOf(null, true, steps);
            }
            Steps(steps, separatorFirst: true);
            return new XPathOf(null, true, steps);
        }
        Steps(steps, separatorFirst: false);
        return new XPathOf(null, false, steps);
    }

    private static bool StartsStep((string Kind, string Text) token) =>
        token.Kind == "name" || token.Kind == "op" && token.Text is "star" or "@" or "." or "..";

    private void Steps(List<XStep> steps, bool separatorFirst)
    {
        if (!separatorFirst)
        {
            steps.Add(Step());
        }
        while (true)
        {
            if (Take("//"))
            {
                steps.Add(new XStep(XAxis.DescendantOrSelf, XTest.Node, null, "", []));
            }
            else if (!Take("/"))
            {
                return;
            }
            steps.Add(Step());
        }
    }

    private XStep Step()
    {
        Count();
        if (Take("."))
        {
            return new XStep(XAxis.Self, XTest.Node, null, "", []);
        }
        if (Take(".."))
        {
            return new XStep(XAxis.Parent, XTest.Node, null, "", []);
        }
        XAxis axis = XAxis.Child;
        if (Take("@"))
        {
            axis = XAxis.Attribute;
        }
        else if (Peek.Kind == "name" && _tokens[_next + 1] is ("op", "::"))
        {
            axis = Peek.Text switch
            {
                "child" => XAxis.Child,
                "descendant" => XAxis.Descendant,
                "parent" => XAxis.Parent,
                "ancestor" => XAxis.Ancestor,
                "following-sibling" => XAxis.FollowingSibling,
                "preceding-sibling" => XAxis.PrecedingSibling,
                "following" => XAxis.Following,
                "preceding" => XAxis.Preceding,
                "attribute" => XAxis.Attribute,
                "namespace" => XAxis.Namespace,
                "self" => XAxis.Self,
                "descendant-or-self" => XAxis.DescendantOrSelf,
                "ancestor-or-self" => XAxis.AncestorOrSelf,
                _ => throw Error(),
            };
            _next += 2;
        }
        if (Take("star"))
        {
            return new XStep(axis, XTest.AnyName, null, "", Predicates());
        }
        if (Peek.Kind != "name")
        {
            throw Error();
        }
        string name = _tokens[_next++].Text;
        if (Take("("))
        {
            XTest kind = name switch
            {
                "node" => XTest.Node,
                "text" => XTest.Text,
                "comment" => XTest.Comment,
                "processing-instruction" => XTest.ProcessingInstruction,
                _ => throw Error(),
            };
            string target = "";
            if (kind == XTest.ProcessingInstruction && Peek.Kind == "literal")
            {
                target = _tokens[_next++].Text;
            }
            Expect(")");
            return new XStep(axis, kind, null, target, Predicates());
        }
        int colon = name.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return new XStep(axis, XTest.Name, null, name, Predicates());
        }
        string uri = _resolve(name[..colon]);
        string local = name[(colon + 1)..];
        return new XStep(axis, local == "*" ? XTest.AnyInNamespace : XTest.Name, uri, local, Predicates());
    }

    private List<XExpr> Predicates()
    {
        var predicates = new List<XExpr>();
        while (Take("["))
        {
            Count();
            predicates.Add(Expression());
            Expect("]");
        }
        return predicates;
    }

    private XExpr Primary()
    {
        Count();
        (string kind, string text) = _tokens[_next++];
        switch (kind)
        {
            case "literal":
                return new XLiteral(text);
            case "number":
                return new XNumber(double.Parse(text, CultureInfo.InvariantCulture));
            case "name":
                Expect("(");
                var arguments = new List<XExpr>();
                if (!Take(")"))
                {
                    do
                    {
                        Count();
                        arguments.Add(Expression());
                    }
                    while (Take(","));
                    Expect(")");
                }
                (int min, int max) = XPathEvaluation.Arity(text);
                if (arguments.Count < min || arguments.Count > max)
                {
                    throw Error();
                }
                return new XCall(text, arguments);
            case "op" when text == "(":
                XExpr e = Expression();
                Expect(")");
                return e;
            default:
                // No variable can be bound through the DOM API.
                throw Error();
        }
    }
}
