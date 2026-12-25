using RecursiveAI.OneWebRuntime.Encoding;
using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

// Node creation, import and adoption on Document (DOM §4.5), over the mutable layer's node model.
public partial class Document
{
    private DOMImplementation? _implementation;

    /// <summary>Implements <c>implementation</c>: one object per document.</summary>
    public virtual partial DOMImplementation Implementation => _implementation ??= DOMImplementation.For(this);

    /// <summary>Implements <c>contentType</c>: <c>text/html</c>, or the type the document was made with.</summary>
    public virtual partial string ContentType => Doc.ContentType;

    /// <summary>Implements <c>compatMode</c>: <c>BackCompat</c> in quirks mode, else <c>CSS1Compat</c>.</summary>
    public virtual partial string CompatMode => Doc.CompatMode;

    // What the document's bytes were decoded as; UTF-8 for one that script or the host made from characters.
    internal string EncodingName { get; set; } = "UTF-8";

    /// <summary>The legacy encoding the document's URL queries and forms are sent in; null for UTF-8.</summary>
    internal WebEncoding? UrlEncoding => EncodingName == "UTF-8" ? null : Encoders.Output(WebEncoding.ForLabel(EncodingName));

    /// <summary>Implements <c>characterSet</c>: the encoding the document was decoded with.</summary>
    public virtual partial string CharacterSet => EncodingName;

    /// <summary>Implements <c>charset</c>.</summary>
    public virtual partial string Charset => EncodingName;

    /// <summary>Implements <c>inputEncoding</c>.</summary>
    public virtual partial string InputEncoding => EncodingName;

    /// <summary>Implements <c>defaultView</c> (HTML): the window of the document; null for a document with no browsing context (<c>createHTMLDocument</c>, <c>new Document()</c>).</summary>
    public virtual partial Window? DefaultView => Ctx.DefaultView;

    /// <summary>Implements <c>location</c> (HTML): the window's location; null for a document with no browsing context.</summary>
    public virtual partial Location? Location => Ctx.DefaultView?.Location;

    /// <summary>Implements <c>doctype</c>: the document's first doctype child, or null.</summary>
    public virtual partial DocumentType? Doctype => (DocumentType?)Ctx.Wrap(Doc.Doctype);

    /// <summary>
    /// Implements <c>currentScript</c> (HTML §3.1.3): the <c>script</c> element whose classic script is running, null for module scripts and for
    /// scripts in a shadow tree.
    /// </summary>
    public virtual partial Union<HTMLScriptElement, Svg.SVGScriptElement>? CurrentScript
    {
        get
        {
            var node = Ctx.CurrentScriptSource?.Invoke() ?? default;
            if (node.IsNull || !ReferenceEquals(node.Document, Doc))
            {
                return null;
            }
            switch (Ctx.Wrap(node))
            {
                case HTMLScriptElement html:
                    return new Union<HTMLScriptElement, Svg.SVGScriptElement>(html);
                case Svg.SVGScriptElement svg:
                    return new Union<HTMLScriptElement, Svg.SVGScriptElement>(svg);
                default:
                    return null;
            }
        }
    }

    private IDocumentInput Parser => Ctx.ParserSource?.Invoke() ?? throw new DomException("The document has no parser.", "InvalidStateError");

    /// <summary>Implements <c>open()</c> (HTML §8.4.2): discards the document's content and starts a new input stream for <c>write</c>.</summary>
    protected virtual partial Document OpenCore(string? unused1, string? unused2)
    {
        Run(Parser.Open);
        return this;
    }

    /// <summary>Implements <c>close()</c> (HTML §8.4.3): ends the input stream <c>open</c> or an implied open began.</summary>
    protected virtual partial void CloseCore() => Run(Parser.Close);

    /// <summary>Implements <c>write(...text)</c> (HTML §8.4.3): inserts at the parser's insertion point, or opens the document first when there is none.</summary>
    protected virtual partial void WriteCore(params IReadOnlyList<string> text) => Run(() => Parser.Write(string.Concat(text), lineFeed: false));

    /// <summary>Implements <c>writeln(...text)</c>.</summary>
    protected virtual partial void WritelnCore(params IReadOnlyList<string> text) => Run(() => Parser.Write(string.Concat(text), lineFeed: true));

    /// <summary>Implements <c>createElement(localName, options)</c> (DOM §4.5): lower-cased in an HTML document, case kept in an XML document.</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> for a name that is not a valid element local name.</exception>
    protected virtual partial Element CreateElementCore(string localName, Union<string, ElementCreationOptions>? options)
    {
        ArgumentNullException.ThrowIfNull(localName);
        string? isValue = options is { } u && u.Is2 ? u.As2().Is : null; // DOM createElement: "is" comes from a dictionary argument only
        var registry = options is { } r && r.Is2 ? r.As2().CustomElementRegistry : null;
        if (registry is not null && !Doc.IsXmlDocument)
        {
            return CreateInRegistry(localName, isValue, registry);
        }

        return Run((self: this, localName, isValue), static s => (Element)s.self.Ctx.Wrap(s.self.Doc.CreateElementDom(s.localName, s.isValue))!);
    }

    // Apart from CreateElementCore: a lambda that captures a parameter is allocated as its method is entered, so here only this case pays for it.
    private Element CreateInRegistry(string localName, string? isValue, Html.CustomElementRegistry registry)
    {
        // DOM createElement step 3-4: an HTML document lower-cases the name; the element then takes the given registry.
        // Workaround: OneHtml has no CreateElementDom overload with a registry; ask: CreateElementDom(localName, isValue, registry).
        string lower = string.Create(localName.Length, localName, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                span[i] = c is >= (char)65 and <= (char)90 ? (char)(c + 32) : c; // ASCII case folding only
            }
        });
        return Run(() => (Element)Ctx.Wrap(Doc.CreateElement(lower, ElementNamespace.Html, isValue, registry.Core))!);
    }

    /// <summary>Implements <c>createElementNS(namespace, qualifiedName, options)</c> (DOM §4.5: validate and extract, then create).</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> or <c>NamespaceError</c>.</exception>
    protected virtual partial Element CreateElementNSCore(string? @namespace, string qualifiedName, Union<string, ElementCreationOptions>? options)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        string? isValue = options is { } u && u.Is2 ? u.As2().Is : null;
        var registry = options is { } r && r.Is2 ? r.As2().CustomElementRegistry : null;
        if (registry is not null && @namespace == "http://www.w3.org/1999/xhtml" && qualifiedName.IndexOf(':') < 0)
        {
            // Workaround: OneHtml has no CreateElementNS overload with a registry; ask: CreateElementNS(uri, name, isValue, registry). Only the
            // unprefixed HTML-namespace case (the one that can have a definition without a prefix) takes the registry here.
            return Run(() => (Element)Ctx.Wrap(Doc.CreateElement(qualifiedName, ElementNamespace.Html, isValue, registry.Core))!);
        }

        return Run(() => (Element)Ctx.Wrap(Doc.CreateElementNS(@namespace, qualifiedName, isValue))!);
    }

    /// <summary>Implements <c>createAttribute(localName)</c>.</summary>
    public virtual partial Attr CreateAttribute(string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return Run(() => Ctx.WrapAttr(Doc.CreateAttribute(localName)));
    }

    /// <summary>Implements <c>createAttributeNS(namespace, qualifiedName)</c>.</summary>
    public virtual partial Attr CreateAttributeNS(string? @namespace, string qualifiedName)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return Run(() => Ctx.WrapAttr(Doc.CreateAttributeNS(@namespace, qualifiedName)));
    }

    /// <summary>Implements <c>createCDATASection(data)</c>.</summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> in an HTML document; <c>InvalidCharacterError</c> for data containing <c>]]&gt;</c>.</exception>
    public virtual partial CDATASection CreateCDATASection(string data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => (CDATASection)Ctx.Wrap(Doc.CreateCDataSection(data))!);
    }

    /// <summary>Implements <c>createProcessingInstruction(target, data)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> for a bad target or data containing <c>?&gt;</c>.</exception>
    public virtual partial ProcessingInstruction CreateProcessingInstruction(string target, string data)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(data);
        return Run(() => (ProcessingInstruction)Ctx.Wrap(Doc.CreateProcessingInstruction(target, data))!);
    }

    /// <summary>Implements <c>getElementsByTagNameNS(namespace, localName)</c>.</summary>
    public virtual partial HTMLCollection GetElementsByTagNameNS(string? @namespace, string localName)
    {
        ArgumentNullException.ThrowIfNull(localName);
        return LiveHtmlCollection.ForTagNameNS(this, @namespace, localName);
    }

    /// <summary>
    /// Implements <c>importNode(node, options)</c> (DOM §4.5): a copy of the node in this document; the original is untouched. A document or
    /// shadow root cannot be imported.
    /// </summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a document or shadow root.</exception>
    protected virtual partial Node ImportNodeCore(Node node, Union<bool, ImportNodeOptions> options)
    {
        ArgumentNullException.ThrowIfNull(node);
        bool deep = options.Is1 ? options.As1() : !options.As2().SelfOnly;
        if (node is AttrImpl attr)
        {
            return Run(() => Ctx.WrapAttr(Doc.ImportNode(attr.Handle)));
        }
        if (node.MNode.Kind == NodeKind.ShadowRoot || node.MNode.Kind == NodeKind.Document)
        {
            throw new DomException("A " + node.MNode.Kind + " node cannot be imported.", "NotSupportedError");
        }
        var registry = options.Is2 ? options.As2().CustomElementRegistry : null;
        return Run(() => Ctx.Wrap(Doc.ImportNode(node.MNode, deep, registry?.Core))!);
    }

    /// <summary>
    /// Implements <c>adoptNode(node)</c> (DOM §4.5): takes the node out of its parent and makes it a node of this document; a node of another
    /// document keeps its object, so identity holds, and a custom element gets its <c>adoptedCallback</c>.
    /// </summary>
    /// <exception cref="DomException"><c>NotSupportedError</c> for a document; <c>HierarchyRequestError</c> for a shadow root.</exception>
    protected virtual partial Node AdoptNodeCore(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is AttrImpl attr)
        {
            return Run(() =>
            {
                var handle = attr.Handle;
                var owner = handle.OwnerElement;
                if (!owner.IsNull)
                {
                    owner.RemoveAttributeNode(handle);
                }
                if (!ReferenceEquals(handle.Document, Doc))
                {
                    var copy = Doc.ImportNode(handle);
                    var oldHost = attr.Ctx;
                    oldHost.TakeAttrObject(handle);
                    attr.Rebind(Ctx, copy);
                    Ctx.PutAttrObject(copy, attr);
                    handle.Document!.ReleaseAttribute(handle);
                }
                return (Node)attr;
            });
        }
        return Run(() => Ctx.Wrap(Ctx.AdoptNode(node.MNode))!);
    }
}

public partial class DocumentFragment
{
    private partial void Construct()
    {
        var host = DomHost.ForConstructor();
        host.BindNew(this, host.Document.CreateDocumentFragment());
    }
}

public partial class Text
{
    private partial void Construct(string data)
    {
        var host = DomHost.ForConstructor();
        host.BindNew(this, host.Document.CreateTextNode(data));
    }
}

public partial class Comment
{
    private partial void Construct(string data)
    {
        var host = DomHost.ForConstructor();
        host.BindNew(this, host.Document.CreateComment(data));
    }
}

public partial class Document
{
    // DOM §4.5 "new Document()": an XML document with no content, made for the current global's document.
    private partial void Construct()
    {
        var host = DomHost.ForConstructor();
        var document = MutableDocument.CreateEmpty();
        host.CreateSibling(document, this);
    }
}

public partial class CDATASection
{
    internal static CDATASection NewCDATASection() => new();
}

public partial class XMLDocument
{
    internal static XMLDocument NewXMLDocument() => new();
}

public partial class ProcessingInstruction
{
    /// <summary>Implements <c>target</c>.</summary>
    public virtual partial string Target => MNode.LocalName;

    /// <summary>Implements <c>sheet</c>: null; a processing instruction does not link a style sheet here.</summary>
    public virtual partial Cssom.CSSStyleSheet? Sheet => null;
}

public partial class DocumentType
{
    /// <summary>Implements <c>name</c>.</summary>
    public virtual partial string Name => MNode.LocalName;

    /// <summary>Implements <c>publicId</c>.</summary>
    public virtual partial string PublicId => MNode.PublicId;

    /// <summary>Implements <c>systemId</c>.</summary>
    public virtual partial string SystemId => MNode.SystemId;

    /// <summary>Implements <c>before(...nodes)</c>.</summary>
    protected virtual partial void BeforeCore(params IReadOnlyList<Union<Node, string>> nodes) => BeforeImpl(nodes);

    /// <summary>Implements <c>after(...nodes)</c>.</summary>
    protected virtual partial void AfterCore(params IReadOnlyList<Union<Node, string>> nodes) => AfterImpl(nodes);

    /// <summary>Implements <c>replaceWith(...nodes)</c>.</summary>
    protected virtual partial void ReplaceWithCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceWithImpl(nodes);

    /// <summary>Implements <c>remove()</c>.</summary>
    protected virtual partial void RemoveCore() => RemoveImpl();
}

/// <summary><c>DOMImplementation</c> (DOM §4.5.1): makes document types and documents that have no browsing context.</summary>
public partial class DOMImplementation
{
    private Document _owner = null!;

    internal static DOMImplementation For(Document owner) => new() { _owner = owner };

    /// <summary>Implements <c>createDocumentType(name, publicId, systemId)</c>.</summary>
    /// <exception cref="DomException"><c>InvalidCharacterError</c> for a name that is not valid.</exception>
    public virtual partial DocumentType CreateDocumentType(string name, string publicId, string systemId)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(publicId);
        ArgumentNullException.ThrowIfNull(systemId);
        return Node.Run(() => (DocumentType)_owner.Ctx.Wrap(_owner.Doc.CreateDocumentType(name, publicId, systemId))!);
    }

    /// <summary>Implements <c>createDocument(namespace, qualifiedName, doctype)</c>: an <c>XMLDocument</c>.</summary>
    public virtual partial XMLDocument CreateDocument(string? @namespace, string qualifiedName, DocumentType? doctype)
    {
        ArgumentNullException.ThrowIfNull(qualifiedName);
        return Node.Run(() =>
        {
            var oldDoctype = doctype is null ? default : doctype.MNode;
            var document = MutableDocument.ImplementationCreateDocument(@namespace, qualifiedName, oldDoctype);
            var sibling = _owner.Ctx.CreateSibling(document, XMLDocument.NewXMLDocument());
            if (doctype is not null)
            {
                // DOM createDocument step 3: the doctype is adopted by the new document; its object follows it.
                for (var child = document.Root.FirstChild; !child.IsNull; child = child.NextSibling)
                {
                    if (child.Kind == NodeKind.DocumentType)
                    {
                        sibling.MoveObjectFrom(_owner.Ctx, oldDoctype, child);
                        break;
                    }
                }
            }

            return (XMLDocument)sibling.DocumentObject;
        });
    }

    /// <summary>Implements <c>createHTMLDocument(title)</c>: an HTML document with <c>html</c>, <c>head</c>, an optional <c>title</c> and <c>body</c>.</summary>
    public virtual partial Document CreateHTMLDocument(string? title) =>
        Node.Run(() => _owner.Ctx.CreateSibling(MutableDocument.CreateHtmlDocument(title)).DocumentObject);

    /// <summary>Implements <c>hasFeature()</c>: always true (DOM §4.5.1).</summary>
    public virtual partial bool HasFeature() => true;
}
