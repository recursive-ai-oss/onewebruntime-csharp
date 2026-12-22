using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Dom;

// DOM §8 (XPath): the platform objects over XPathParser and XPathEvaluation.

public partial class Document
{
    /// <summary><c>createExpression(expression, resolver)</c> (DOM §8): parses once for repeated evaluation.</summary>
    /// <exception cref="DomException"><c>SyntaxError</c> or <c>NamespaceError</c>.</exception>
    public virtual partial XPathExpression CreateExpression(string expression, XPathNSResolver? resolver) => XPathExpression.Parse(expression, resolver);

    /// <summary><c>createNSResolver(nodeResolver)</c>: returns the node itself, whose <c>lookupNamespaceURI</c> resolves prefixes.</summary>
    public virtual partial Node CreateNSResolver(Node nodeResolver) => nodeResolver;

    /// <summary><c>evaluate(expression, contextNode, resolver, type, result)</c> (DOM §8).</summary>
    /// <exception cref="DomException"><c>SyntaxError</c>, <c>NamespaceError</c> or <c>NotSupportedError</c>.</exception>
    /// <exception cref="ArgumentException">The value cannot be converted to the requested type.</exception>
    public virtual partial XPathResult Evaluate(string expression, Node contextNode, XPathNSResolver? resolver, ushort type, XPathResult? result) =>
        XPathExpression.Parse(expression, resolver).Evaluate(contextNode, type, result);
}

public partial class XPathEvaluator
{
    private partial void Construct() => _ = this;

    /// <summary><c>createExpression</c>, as <see cref="Document.CreateExpression(string, XPathNSResolver?)"/>.</summary>
    public virtual partial XPathExpression CreateExpression(string expression, XPathNSResolver? resolver) => XPathExpression.Parse(expression, resolver);

    /// <summary><c>createNSResolver</c>: returns the node itself.</summary>
    public virtual partial Node CreateNSResolver(Node nodeResolver) => nodeResolver;

    /// <summary><c>evaluate</c>, as <c>Document.evaluate</c>.</summary>
    public virtual partial XPathResult Evaluate(string expression, Node contextNode, XPathNSResolver? resolver, ushort type, XPathResult? result) =>
        XPathExpression.Parse(expression, resolver).Evaluate(contextNode, type, result);
}

public partial class XPathExpression
{
    private XExpr? _expression;

    internal static XPathExpression Parse(string expression, XPathNSResolver? resolver)
    {
        ArgumentNullException.ThrowIfNull(expression);
        XExpr parsed = XPathParser.Parse(expression, prefix =>
            prefix == "xml" ? "http://www.w3.org/XML/1998/namespace"
            : resolver?.LookupNamespaceURI(prefix) is { Length: > 0 } uri ? uri
            : throw WebErrors.Dom("The namespace prefix '" + prefix + "' cannot be resolved.", "NamespaceError"));
        return new XPathExpression { _expression = parsed };
    }

    /// <summary><c>evaluate(contextNode, type, result)</c> (DOM §8). A passed result object is not reused.</summary>
    public virtual partial XPathResult Evaluate(Node contextNode, ushort type, XPathResult? result)
    {
        ArgumentNullException.ThrowIfNull(contextNode);
        if (contextNode is DocumentType or DocumentFragment)
        {
            throw WebErrors.Dom("This node cannot be the context of an XPath expression.", "NotSupportedError");
        }
        object value = new XPathEvaluation().Evaluate(_expression!, new XPathEvaluation.Frame(contextNode, 1, 1));
        return XPathResult.Make(value, type, contextNode as Document ?? contextNode.OwnerDocument);
    }
}

public partial class XPathResult
{
    private ushort _type;
    private object _value = "";
    private int _next;
    private Document? _document;
    private long _version;

    internal static XPathResult Make(object value, ushort type, Document? document)
    {
        if (type == AnyType)
        {
            type = value switch { double => NumberType, string => StringType, bool => BooleanType, _ => UnorderedNodeIteratorType };
        }
        object converted = type switch
        {
            NumberType => XPathEvaluation.Number(value),
            StringType => XPathEvaluation.String(value),
            BooleanType => XPathEvaluation.Boolean(value),
            >= UnorderedNodeIteratorType and <= FirstOrderedNodeType => XPathEvaluation.Nodes(value),
            _ => throw WebErrors.Dom("Unknown XPath result type.", "NotSupportedError"),
        };
        return new XPathResult { _type = type, _value = converted, _document = document, _version = document?.MNode.Document!.TreeVersion ?? 0 };
    }

    private T As<T>(ushort first, ushort last) =>
        _type >= first && _type <= last ? (T)_value : throw WebErrors.TypeError("The XPath result is of another type.");

    private bool IsIterator => _type is UnorderedNodeIteratorType or OrderedNodeIteratorType;

    /// <summary><c>resultType</c>.</summary>
    public virtual partial ushort ResultType => _type;

    /// <summary><c>numberValue</c>.</summary>
    public virtual partial double NumberValue => As<double>(NumberType, NumberType);

    /// <summary><c>stringValue</c>.</summary>
    public virtual partial string StringValue => As<string>(StringType, StringType);

    /// <summary><c>booleanValue</c>.</summary>
    public virtual partial bool BooleanValue => As<bool>(BooleanType, BooleanType);

    /// <summary><c>singleNodeValue</c>.</summary>
    public virtual partial Node? SingleNodeValue =>
        As<List<Node>>(AnyUnorderedNodeType, FirstOrderedNodeType) is { Count: > 0 } nodes ? nodes[0] : null;

    /// <summary><c>invalidIteratorState</c>: whether the document changed since an iterator result was made.</summary>
    public virtual partial bool InvalidIteratorState => IsIterator && _document is { } d && d.MNode.Document!.TreeVersion != _version;

    /// <summary><c>snapshotLength</c>.</summary>
    public virtual partial uint SnapshotLength => (uint)As<List<Node>>(UnorderedNodeSnapshotType, OrderedNodeSnapshotType).Count;

    /// <summary><c>snapshotItem(index)</c>.</summary>
    public virtual partial Node? SnapshotItem(uint index)
    {
        List<Node> nodes = As<List<Node>>(UnorderedNodeSnapshotType, OrderedNodeSnapshotType);
        return index < nodes.Count ? nodes[(int)index] : null;
    }

    /// <summary><c>iterateNext()</c>.</summary>
    /// <exception cref="DomException"><c>InvalidStateError</c> after the document changed.</exception>
    public virtual partial Node? IterateNext()
    {
        List<Node> nodes = As<List<Node>>(UnorderedNodeIteratorType, OrderedNodeIteratorType);
        if (InvalidIteratorState)
        {
            throw WebErrors.Dom("The document has changed since the result was made.", "InvalidStateError");
        }
        return _next < nodes.Count ? nodes[_next++] : null;
    }
}
