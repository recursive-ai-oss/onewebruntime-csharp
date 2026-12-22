using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Dom;

// XPath 1.0 over the DOM, as browsers do it: an unprefixed name test matches HTML elements of an HTML document by ASCII-lowercased
// local name (HTML §8.1 "XPath 1.0"), attribute nodes are Attr objects, and adjacent text nodes stay separate nodes. A value is a
// bool, a double, a string or a List<Node>.
internal sealed class XPathEvaluation
{
    private const string HtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";

    private static readonly System.Buffers.SearchValues<char> s_numberCharacters = System.Buffers.SearchValues.Create("0123456789.-");

    private int _work;

    internal readonly record struct Frame(Node Node, int Position, int Size);

    // A page's own expression can multiply axes without end; past this it is stopped rather than left to hang the loop.
    private void Spend()
    {
        if (++_work > 20_000_000)
        {
            throw WebErrors.Dom("The XPath expression takes too long to evaluate.", "NotSupportedError");
        }
    }

    internal static (int Min, int Max) Arity(string function) => function switch
    {
        "last" or "position" or "true" or "false" => (0, 0),
        "local-name" or "namespace-uri" or "name" or "string" or "string-length" or "normalize-space" or "number" => (0, 1),
        "count" or "id" or "boolean" or "not" or "lang" or "sum" or "floor" or "ceiling" or "round" => (1, 1),
        "starts-with" or "contains" or "substring-before" or "substring-after" => (2, 2),
        "substring" => (2, 3),
        "translate" => (3, 3),
        "concat" => (2, int.MaxValue),
        _ => throw WebErrors.Dom("'" + function + "' is not an XPath function.", "SyntaxError"),
    };

    internal object Evaluate(XExpr e, Frame frame)
    {
        Spend();
        switch (e)
        {
            case XNumber n:
                return n.Value;
            case XLiteral l:
                return l.Value;
            case XNegate n:
                return -Number(Evaluate(n.Operand, frame));
            case XBinary b:
                return Binary(b, frame);
            case XCall c:
                return Call(c, frame);
            case XFilter f:
                return Filter(Nodes(Evaluate(f.Primary, frame)), f.Predicates);
            case XPathOf p:
                return Path(p, frame);
            default:
                throw new InvalidOperationException("Unknown XPath expression.");
        }
    }

    internal static List<Node> Nodes(object value) =>
        value as List<Node> ?? throw WebErrors.TypeError("The XPath value is not a node set.");

    private List<Node> Path(XPathOf path, Frame frame)
    {
        List<Node> current;
        if (path.Start is { } start)
        {
            current = Nodes(Evaluate(start, frame));
        }
        else if (path.Absolute)
        {
            Node root = frame.Node is Attr { OwnerElement: { } owner } ? owner : frame.Node;
            while (root.ParentNode is { } up)
            {
                root = up;
            }
            current = [root];
        }
        else
        {
            current = [frame.Node];
        }

        foreach (XStep step in path.Steps)
        {
            var found = new List<Node>();
            var seen = new HashSet<Node>(ReferenceEqualityComparer.Instance);
            bool ordered = true;
            foreach (Node context in current)
            {
                var matched = new List<Node>();
                foreach (Node candidate in Axis(step.Axis, context))
                {
                    Spend();
                    if (Matches(step, candidate))
                    {
                        matched.Add(candidate);
                    }
                }
                foreach (Node n in Filter(matched, step.Predicates))
                {
                    if (seen.Add(n))
                    {
                        found.Add(n);
                    }
                }
                ordered = current.Count == 1 && step.Axis is not (XAxis.Ancestor or XAxis.AncestorOrSelf or XAxis.Preceding or XAxis.PrecedingSibling);
            }
            if (!ordered)
            {
                Sort(found);
            }
            current = found;
        }
        return current;
    }

    // Predicates count positions along the order of the list they are given (§2.4): the axis order for a step.
    private List<Node> Filter(List<Node> nodes, List<XExpr> predicates)
    {
        foreach (XExpr predicate in predicates)
        {
            var kept = new List<Node>(nodes.Count);
            for (int i = 0; i < nodes.Count; i++)
            {
                object value = Evaluate(predicate, new Frame(nodes[i], i + 1, nodes.Count));
                if (value is double position ? position == i + 1 : Boolean(value))
                {
                    kept.Add(nodes[i]);
                }
            }
            nodes = kept;
        }
        return nodes;
    }

    internal static void Sort(List<Node> nodes) => nodes.Sort(static (a, b) =>
        ReferenceEquals(a, b) ? 0 : (a.CompareDocumentPosition(b) & Node.DocumentPositionFollowing) != 0 ? -1 : 1);

    private static IEnumerable<Node> Descendants(Node node)
    {
        Node? n = node.FirstChild;
        while (n is not null)
        {
            yield return n;
            if (n.FirstChild is { } child)
            {
                n = child;
                continue;
            }
            while (n is not null && !ReferenceEquals(n, node) && n.NextSibling is null)
            {
                n = n.ParentNode;
            }
            n = n is null || ReferenceEquals(n, node) ? null : n.NextSibling;
        }
    }

    private static Node? Parent(Node node) => node is Attr a ? a.OwnerElement : node.ParentNode;

    // In axis order: reverse axes run from the context node outwards.
    private static IEnumerable<Node> Axis(XAxis axis, Node node)
    {
        switch (axis)
        {
            case XAxis.Self:
                yield return node;
                break;
            case XAxis.Child:
                for (Node? c = node.FirstChild; c is not null; c = c.NextSibling)
                {
                    yield return c;
                }
                break;
            case XAxis.Descendant:
            case XAxis.DescendantOrSelf:
                if (axis == XAxis.DescendantOrSelf)
                {
                    yield return node;
                }
                foreach (Node d in Descendants(node))
                {
                    yield return d;
                }
                break;
            case XAxis.Parent:
                if (Parent(node) is { } parent)
                {
                    yield return parent;
                }
                break;
            case XAxis.Ancestor:
            case XAxis.AncestorOrSelf:
                for (Node? up = axis == XAxis.Ancestor ? Parent(node) : node; up is not null; up = Parent(up))
                {
                    yield return up;
                }
                break;
            case XAxis.FollowingSibling:
                for (Node? s = node.NextSibling; s is not null; s = s.NextSibling)
                {
                    yield return s;
                }
                break;
            case XAxis.PrecedingSibling:
                for (Node? s = node.PreviousSibling; s is not null; s = s.PreviousSibling)
                {
                    yield return s;
                }
                break;
            case XAxis.Following:
                if (node is Attr { OwnerElement: { } owner })
                {
                    foreach (Node d in Descendants(owner))
                    {
                        yield return d;
                    }
                    node = owner;
                }
                for (Node? at = node; at is not null; at = at.ParentNode)
                {
                    for (Node? s = at.NextSibling; s is not null; s = s.NextSibling)
                    {
                        yield return s;
                        foreach (Node d in Descendants(s))
                        {
                            yield return d;
                        }
                    }
                }
                break;
            case XAxis.Preceding:
                for (Node? at = node is Attr a ? a.OwnerElement : node; at is not null; at = at.ParentNode)
                {
                    for (Node? s = at.PreviousSibling; s is not null; s = s.PreviousSibling)
                    {
                        var subtree = new List<Node> { s };
                        subtree.AddRange(Descendants(s));
                        for (int i = subtree.Count - 1; i >= 0; i--)
                        {
                            yield return subtree[i];
                        }
                    }
                }
                break;
            case XAxis.Attribute:
                if (node is Element element)
                {
                    NamedNodeMap attributes = element.Attributes;
                    for (uint i = 0; i < attributes.Length; i++)
                    {
                        // Namespace declarations are not attribute nodes in XPath (§5.3).
                        if (attributes.Item(i) is { } attribute && attribute.NamespaceURI != "http://www.w3.org/2000/xmlns/")
                        {
                            yield return attribute;
                        }
                    }
                }
                break;
            default:
                // The DOM has no namespace nodes.
                break;
        }
    }

    private static bool Matches(XStep step, Node node)
    {
        // DocumentType is not part of the XPath data model.
        if (node.NodeType == Node.DocumentTypeNode)
        {
            return false;
        }
        switch (step.Test)
        {
            case XTest.Node:
                return true;
            case XTest.Text:
                return node.NodeType is Node.TextNode or Node.CdataSectionNode;
            case XTest.Comment:
                return node.NodeType == Node.CommentNode;
            case XTest.ProcessingInstruction:
                return node.NodeType == Node.ProcessingInstructionNode && (step.Name.Length == 0 || node.NodeName == step.Name);
        }

        // A name test selects the axis's principal node type: attributes on the attribute axis, elements elsewhere.
        if (step.Axis == XAxis.Attribute)
        {
            var attribute = (Attr)node;
            return step.Test switch
            {
                XTest.AnyName => true,
                XTest.AnyInNamespace => attribute.NamespaceURI == step.Namespace,
                _ => attribute.LocalName == step.Name && attribute.NamespaceURI == step.Namespace,
            };
        }
        if (node is not Element element)
        {
            return false;
        }
        switch (step.Test)
        {
            case XTest.AnyName:
                return true;
            case XTest.AnyInNamespace:
                return element.NamespaceURI == step.Namespace;
        }
        if (step.Namespace is not null)
        {
            return element.LocalName == step.Name && element.NamespaceURI == step.Namespace;
        }
        if (element.NamespaceURI == HtmlNamespace && element.OwnerDocument?.ContentType == "text/html")
        {
            return element.LocalName.Length == step.Name.Length && string.Equals(element.LocalName, step.Name, StringComparison.OrdinalIgnoreCase);
        }
        return element.LocalName == step.Name && element.NamespaceURI is null;
    }

    private object Binary(XBinary b, Frame frame)
    {
        if (b.Op is "or" or "and")
        {
            bool left = Boolean(Evaluate(b.Left, frame));
            return b.Op == "or" ? left || Boolean(Evaluate(b.Right, frame)) : left && Boolean(Evaluate(b.Right, frame));
        }
        object l = Evaluate(b.Left, frame);
        object r = Evaluate(b.Right, frame);
        switch (b.Op)
        {
            case "|":
                var union = new List<Node>(Nodes(l));
                var seen = new HashSet<Node>(union, ReferenceEqualityComparer.Instance);
                foreach (Node n in Nodes(r))
                {
                    if (seen.Add(n))
                    {
                        union.Add(n);
                    }
                }
                Sort(union);
                return union;
            case "+":
                return Number(l) + Number(r);
            case "-":
                return Number(l) - Number(r);
            case "*":
                return Number(l) * Number(r);
            case "div":
                return Number(l) / Number(r);
            case "mod":
                return Number(l) % Number(r);
            default:
                return Compare(b.Op, l, r);
        }
    }

    // §3.4: a comparison with a node set holds when it holds for some node's string value.
    private bool Compare(string op, object left, object right)
    {
        if (left is List<Node> l)
        {
            if (right is bool)
            {
                return Compare(op, l.Count > 0, right);
            }
            foreach (Node n in l)
            {
                Spend();
                if (Compare(op, right is double ? Number(StringValue(n)) : StringValue(n), right))
                {
                    return true;
                }
            }
            return false;
        }
        if (right is List<Node> r)
        {
            if (left is bool)
            {
                return Compare(op, left, r.Count > 0);
            }
            foreach (Node n in r)
            {
                Spend();
                if (Compare(op, left, left is double ? Number(StringValue(n)) : StringValue(n)))
                {
                    return true;
                }
            }
            return false;
        }
        if (op is "=" or "!=")
        {
            bool equal = left is bool || right is bool ? Boolean(left) == Boolean(right)
                : left is double || right is double ? Number(left) == Number(right)
                : String(left) == String(right);
            return op == "=" ? equal : !equal;
        }
        double a = Number(left), z = Number(right);
        return op switch { "<" => a < z, "<=" => a <= z, ">" => a > z, _ => a >= z };
    }

    internal static bool Boolean(object value) => value switch
    {
        bool b => b,
        double d => d != 0 && !double.IsNaN(d),
        string s => s.Length > 0,
        _ => ((List<Node>)value).Count > 0,
    };

    internal static double Number(object value)
    {
        switch (value)
        {
            case double d:
                return d;
            case bool b:
                return b ? 1 : 0;
        }
        // §4.4: optional whitespace and minus sign around Digits ('.' Digits?)? | '.' Digits; anything else is NaN.
        ReadOnlySpan<char> s = String(value).AsSpan().Trim(" \t\r\n");
        return !s.IsEmpty && !s.ContainsAnyExcept(s_numberCharacters) && s.LastIndexOf('-') <= 0 &&
            double.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : double.NaN;
    }

    internal static string String(object value) => value switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        double d => d == 0 ? "0"
            : double.IsNaN(d) ? "NaN"
            : double.IsPositiveInfinity(d) ? "Infinity"
            : double.IsNegativeInfinity(d) ? "-Infinity"
            // §4.2: no exponent notation.
            : d.ToString("0.#################################", CultureInfo.InvariantCulture),
        _ => ((List<Node>)value) is { Count: > 0 } nodes ? StringValue(nodes[0]) : "",
    };

    private static string StringValue(Node node)
    {
        if (node is not (Document or Element or DocumentFragment))
        {
            return node.NodeValue ?? "";
        }
        var text = new StringBuilder();
        foreach (Node d in Descendants(node))
        {
            if (d.NodeType is Node.TextNode or Node.CdataSectionNode)
            {
                text.Append(d.NodeValue);
            }
        }
        return text.ToString();
    }

    private object Call(XCall call, Frame frame)
    {
        var args = new object[call.Arguments.Count];
        for (int i = 0; i < args.Length; i++)
        {
            args[i] = Evaluate(call.Arguments[i], frame);
        }
        string Text(int i) => i < args.Length ? String(args[i]) : StringValue(frame.Node);
        Node? First() => args.Length == 0 ? frame.Node : Nodes(args[0]) is { Count: > 0 } set ? set[0] : null;

        switch (call.Name)
        {
            case "last":
                return (double)frame.Size;
            case "position":
                return (double)frame.Position;
            case "true":
                return true;
            case "false":
                return false;
            case "not":
                return !Boolean(args[0]);
            case "boolean":
                return Boolean(args[0]);
            case "number":
                return Number(args.Length > 0 ? args[0] : StringValue(frame.Node));
            case "count":
                return (double)Nodes(args[0]).Count;
            case "sum":
                double sum = 0;
                foreach (Node n in Nodes(args[0]))
                {
                    sum += Number(StringValue(n));
                }
                return sum;
            case "floor":
                return Math.Floor(Number(args[0]));
            case "ceiling":
                return Math.Ceiling(Number(args[0]));
            case "round":
                // Halves round towards positive infinity (§4.4).
                return Math.Floor(Number(args[0]) + 0.5);
            case "string":
                return Text(0);
            case "string-length":
                return (double)Text(0).Length;
            case "concat":
                var joined = new StringBuilder();
                for (int i = 0; i < args.Length; i++)
                {
                    joined.Append(Text(i));
                    if (joined.Length > 16 * 1024 * 1024)
                    {
                        throw WebErrors.Dom("The XPath string is too long.", "NotSupportedError");
                    }
                }
                return joined.ToString();
            case "starts-with":
                return Text(0).StartsWith(Text(1), StringComparison.Ordinal);
            case "contains":
                return Text(0).Contains(Text(1), StringComparison.Ordinal);
            case "substring-before":
            {
                int at = Text(0).IndexOf(Text(1), StringComparison.Ordinal);
                return at < 0 ? "" : Text(0)[..at];
            }
            case "substring-after":
            {
                int at = Text(0).IndexOf(Text(1), StringComparison.Ordinal);
                return at < 0 ? "" : Text(0)[(at + Text(1).Length)..];
            }
            case "substring":
            {
                string s = Text(0);
                double from = Math.Floor(Number(args[1]) + 0.5);
                double to = args.Length > 2 ? from + Math.Floor(Number(args[2]) + 0.5) : double.PositiveInfinity;
                if (double.IsNaN(from) || double.IsNaN(to))
                {
                    return "";
                }
                int start = (int)Math.Clamp(from - 1, 0, s.Length);
                int end = (int)Math.Clamp(to - 1, start, s.Length);
                return s[start..end];
            }
            case "normalize-space":
                return string.Join(' ', Text(0).Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
            case "translate":
            {
                string from = Text(1), to = Text(2);
                var result = new StringBuilder();
                foreach (char c in Text(0))
                {
                    int at = from.IndexOf(c, StringComparison.Ordinal);
                    if (at < 0)
                    {
                        result.Append(c);
                    }
                    else if (at < to.Length)
                    {
                        result.Append(to[at]);
                    }
                }
                return result.ToString();
            }
            case "local-name":
                return First() switch { Element el => el.LocalName, Attr a => a.LocalName, { NodeType: Node.ProcessingInstructionNode } pi => pi.NodeName, _ => "" };
            case "namespace-uri":
                return First() switch { Element el => el.NamespaceURI ?? "", Attr a => a.NamespaceURI ?? "", _ => "" };
            case "name":
                return First() switch
                {
                    Element el => el.Prefix is { } p ? p + ":" + el.LocalName : el.LocalName,
                    Attr a => a.Name,
                    { NodeType: Node.ProcessingInstructionNode } pi => pi.NodeName,
                    _ => "",
                };
            case "lang":
            {
                string wanted = String(args[0]);
                for (Node? n = frame.Node; n is not null; n = Parent(n))
                {
                    if (n is Element el && (el.GetAttributeNS(XmlNamespace, "lang") ?? el.GetAttribute("lang")) is { } lang)
                    {
                        return lang.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
                            lang.StartsWith(wanted + "-", StringComparison.OrdinalIgnoreCase);
                    }
                }
                return false;
            }
            default:
                // id(): the elements with any of the whitespace-separated IDs.
                var ids = new List<string>();
                if (args[0] is List<Node> sources)
                {
                    foreach (Node n in sources)
                    {
                        ids.Add(StringValue(n));
                    }
                }
                else
                {
                    ids.Add(String(args[0]));
                }
                var elements = new List<Node>();
                Document? document = frame.Node as Document ?? frame.Node.OwnerDocument;
                foreach (string list in ids)
                {
                    foreach (string id in list.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (document?.GetElementById(id) is { } found && !elements.Contains(found))
                        {
                            elements.Add(found);
                        }
                    }
                }
                Sort(elements);
                return elements;
        }
    }
}
