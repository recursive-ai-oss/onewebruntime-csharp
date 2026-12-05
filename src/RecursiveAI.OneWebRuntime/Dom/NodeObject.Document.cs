using System;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

internal sealed partial class NodeObject
{
    // ---- Document (DOM §4.5) ----

    /// <summary><c>Document.documentElement</c>.</summary>
    public NodeObject? DocumentElement => Host.Wrap(Doc.DocumentElement);

    /// <summary><c>Document.contentType</c>.</summary>
    public static string ContentType => "text/html";

    /// <summary><c>Document.head</c>: the first <c>head</c> child of the document element.</summary>
    public NodeObject? Head => Host.Wrap(HtmlChild("head", frameset: false));

    /// <summary><c>Document.body</c>: the first <c>body</c> (or <c>frameset</c>) child of the <c>html</c> document element.</summary>
    public NodeObject? Body => Host.Wrap(HtmlChild("body", frameset: true));

    private MutableNode HtmlChild(string name, bool frameset)
    {
        var root = Doc.DocumentElement;
        if (root.IsNull || root.Namespace != ElementNamespace.Html || root.LocalName != "html")
        {
            return default;
        }
        for (var c = root.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && c.Namespace == ElementNamespace.Html && (c.LocalName == name || (frameset && c.LocalName == "frameset")))
            {
                return c;
            }
        }
        return default;
    }

    /// <summary><c>Document.title</c> (HTML §3.1.3): the first <c>title</c> element's text, white space stripped and collapsed.</summary>
    public string Title
    {
        get
        {
            var title = FindTitle();
            if (title.IsNull)
            {
                return string.Empty;
            }
            var text = title.TextContent;
            var sb = new System.Text.StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (char c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    pendingSpace = sb.Length > 0;
                }
                else
                {
                    if (pendingSpace)
                    {
                        sb.Append(' ');
                        pendingSpace = false;
                    }
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var title = FindTitle();
            if (title.IsNull)
            {
                var head = HtmlChild("head", frameset: false);
                if (head.IsNull)
                {
                    return;
                }
                title = Doc.CreateElement("title");
                Run(() => head.AppendChild(title));
            }
            Run(() => title.SetTextContent(value));
        }
    }

    private MutableNode FindTitle()
    {
        var root = Doc.DocumentElement;
        for (var n = root; !n.IsNull; n = DomHost.NextInTree(n, root))
        {
            if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == "title")
            {
                return n;
            }
        }
        return default;
    }

    /// <summary><c>Document.createElement(localName)</c>: the name is lower-cased in an HTML document.</summary>
    /// <exception cref="WebDomException"><c>InvalidCharacterError</c> for a name that is not a valid element local name.</exception>
    public NodeObject CreateElement(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return Run(() => Host.Wrap(Doc.CreateElement(localName.ToLowerInvariantAscii()))!);
    }

    /// <summary><c>Document.createElementNS(namespace, qualifiedName)</c> for the HTML, SVG and MathML namespaces and unprefixed names.</summary>
    /// <exception cref="WebDomException"><c>NotSupportedError</c> for another namespace or a prefixed name (the mutable layer has no prefixes yet).</exception>
    public NodeObject CreateElementNs(string? namespaceUri, string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        ElementNamespace? ns = namespaceUri switch
        {
            HtmlNamespace => ElementNamespace.Html,
            SvgNamespace => ElementNamespace.Svg,
            MathMlNamespace => ElementNamespace.MathMl,
            _ => null,
        };
        if (ns is null || qualifiedName.Contains(':', StringComparison.Ordinal))
        {
            throw new WebDomException("Only unprefixed names in the HTML, SVG and MathML namespaces can be created yet.", "NotSupportedError");
        }
        return Run(() => Host.Wrap(Doc.CreateElement(qualifiedName, ns.Value))!);
    }

    /// <summary><c>Document.createTextNode(data)</c>.</summary>
    public NodeObject CreateTextNode(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => Host.Wrap(Doc.CreateTextNode(data))!);
    }

    /// <summary><c>Document.createComment(data)</c>.</summary>
    public NodeObject CreateComment(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => Host.Wrap(Doc.CreateComment(data))!);
    }

    /// <summary><c>Document.createDocumentFragment()</c>.</summary>
    public NodeObject CreateDocumentFragment() => Host.Wrap(Doc.CreateDocumentFragment())!;

    /// <summary><c>Document.importNode(node, deep)</c> for a node of this document (a copy); nodes of another document wait for adoption in the mutable layer.</summary>
    public NodeObject ImportNode(NodeObject node, bool deep = false)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.Host, Host))
        {
            throw new WebDomException("Importing from another document is not supported yet.", "NotSupportedError");
        }
        if (node.Node.Kind is NodeKind.Document or NodeKind.ShadowRoot)
        {
            throw new WebDomException("A " + node.Node.Kind + " node cannot be imported.", "NotSupportedError");
        }
        return node.CloneNode(deep);
    }

    /// <summary><c>Document.adoptNode(node)</c> for a node of this document: removes it from its parent.</summary>
    public NodeObject AdoptNode(NodeObject node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.Host, Host))
        {
            throw new WebDomException("Adopting from another document is not supported yet.", "NotSupportedError");
        }
        if (node.Node.Kind == NodeKind.Document)
        {
            throw new WebDomException("A document cannot be adopted.", "NotSupportedError");
        }
        if (node.Node.Kind == NodeKind.ShadowRoot)
        {
            throw new WebDomException("A shadow root cannot be adopted.", "HierarchyRequestError");
        }
        if (!node.Node.Parent.IsNull)
        {
            node.Remove();
        }
        return node;
    }

    /// <summary><c>Document.getElementsByName(name)</c>: a live collection of the HTML elements whose <c>name</c> attribute equals it.</summary>
    public LiveHtmlCollection GetElementsByName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return LiveHtmlCollection.ForName(this, name);
    }
}
