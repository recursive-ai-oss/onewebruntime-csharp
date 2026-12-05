using System;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;
using static RecursiveAI.OneWebRuntime.Tests.DomFixture;

namespace RecursiveAI.OneWebRuntime.Tests;

// DOM §4.4, §4.5, §4.9: namespaces and prefixes, attribute nodes, node types, import and adoption across documents.
public sealed class NodeModelTests
{
    private const string Svg = "http://www.w3.org/2000/svg";
    private const string Xlink = "http://www.w3.org/1999/xlink";

    [Fact]
    public void CreateElementNS_keeps_prefix_and_namespace()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var e = doc.CreateElementNS("urn:x", "p:Thing");
        Assert.Equal("urn:x", e.NamespaceURI);
        Assert.Equal("p", e.Prefix);
        Assert.Equal("Thing", e.LocalName);
        Assert.Equal("p:Thing", e.TagName);
        Assert.Equal("p:Thing", e.NodeName);
        Assert.Equal("urn:x", e.LookupNamespaceURI("p"));
        Assert.Equal("p", e.LookupPrefix("urn:x"));
        Assert.Equal("NamespaceError", new Action(() => doc.CreateElementNS(null, "p:x")).Name());
        Assert.Equal("InvalidCharacterError", new Action(() => doc.CreateElementNS("urn:x", "a b")).Name());
        var svg = doc.CreateElementNS(Svg, "svg");
        Assert.Equal("svg", svg.TagName);
        doc.Body!.AppendChild(svg);
        Assert.Same(svg, doc.GetElementsByTagNameNS(Svg, "svg").Item(0));
    }

    [Fact]
    public void Attr_nodes_have_identity_and_follow_their_attribute()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var a = doc.Id("a");
        var id1 = a.GetAttributeNode("id")!;
        Assert.Same(id1, a.GetAttributeNode("id"));
        Assert.Same(id1, a.Attributes.GetNamedItem("id"));
        Assert.Same(a, id1.OwnerElement);
        a.SetAttribute("id", "b");
        Assert.Equal("b", id1.Value);
        id1.Value = "c";
        Assert.Equal("c", a.GetAttribute("id"));
        Assert.Same(id1, a.Attributes.Item(0));
        var removed = a.RemoveAttributeNode(id1);
        Assert.Same(id1, removed);
        Assert.Null(id1.OwnerElement);
        Assert.Equal("c", id1.Value);
        Assert.Null(a.GetAttribute("id"));
        Assert.Equal("NotFoundError", new Action(() => a.RemoveAttributeNode(id1)).Name());
        Assert.Null(a.SetAttributeNode(id1));
        Assert.Equal("c", a.GetAttribute("id"));
        var other = doc.CreateElement("i");
        Assert.Equal("InUseAttributeError", new Action(() => other.SetAttributeNode(id1)).Name());
    }

    [Fact]
    public void Namespaced_attributes_and_nodes()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var e = doc.CreateElementNS(Svg, "use");
        e.SetAttributeNS(Xlink, "xlink:href", "#q");
        e.SetAttributeNS("urn:y", "y:k", "v");
        Assert.Equal("#q", e.GetAttributeNS(Xlink, "href"));
        var k = e.GetAttributeNodeNS("urn:y", "k")!;
        Assert.Equal("y", k.Prefix);
        Assert.Equal("y:k", k.Name);
        Assert.Equal("urn:y", k.NamespaceURI);
        Assert.Equal(2u, e.Attributes.Length);
        Assert.Equal(new[] { "xlink:href", "y:k" }, e.GetAttributeNames());
        var made = doc.CreateAttributeNS("urn:z", "z:w");
        Assert.Null(made.OwnerElement);
        Assert.Equal("", made.Value);
        e.SetAttributeNode(made);
        Assert.Same(e, made.OwnerElement);
        e.RemoveAttributeNS("urn:y", "k");
        Assert.Null(k.OwnerElement);
        Assert.Equal("y:k", k.Name);
    }

    [Fact]
    public void Doctype_processing_instruction_and_cdata()
    {
        var (_, doc, _, _) = DomFixture.Make();
        Assert.Equal("html", doc.Doctype!.Name);
        Assert.Equal(10, doc.Doctype.NodeType);
        var dt = doc.Implementation.CreateDocumentType("svg", "-//W3C//", "x.dtd");
        Assert.Equal("-//W3C//", dt.PublicId);
        Assert.Equal("x.dtd", dt.SystemId);
        var pi = doc.CreateProcessingInstruction("t", "d");
        Assert.Equal("t", pi.Target);
        Assert.Equal("d", pi.Data);
        Assert.Equal(7, pi.NodeType);
        Assert.Equal("InvalidCharacterError", new Action(() => doc.CreateProcessingInstruction("t", "a?>b")).Name());
        Assert.Equal("NotSupportedError", new Action(() => doc.CreateCDATASection("x")).Name());
        var xml = doc.Implementation.CreateDocument(null, "root", null);
        Assert.IsType<XMLDocument>(xml, exactMatch: false);
        var cd = xml.CreateCDATASection("a<b");
        Assert.IsType<CDATASection>(cd);
        Assert.Equal(4, cd.NodeType);
        Assert.Equal("#cdata-section", cd.NodeName);
        Assert.Equal("application/xml", xml.ContentType);
        Assert.Equal("root", xml.DocumentElement!.TagName);
    }

    [Fact]
    public void Implementation_makes_documents()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var other = doc.Implementation.CreateHTMLDocument("hi");
        Assert.NotSame(doc, other);
        Assert.Equal("hi", other.Title);
        Assert.Equal("CSS1Compat", other.CompatMode);
        Assert.Same(other, other.DocumentElement!.OwnerDocument);
        Assert.Null(other.OwnerDocument);
        Assert.Same(other.Body, other.QuerySelector("body"));
        Assert.True(other.Implementation.HasFeature());
    }

    [Fact]
    public void ImportNode_copies_and_AdoptNode_moves_with_identity()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var other = doc.Implementation.CreateHTMLDocument("x");
        var a = doc.Id("a");
        var copy = (Element)other.ImportNode(a, true);
        Assert.NotSame(a, copy);
        Assert.Same(other, copy.OwnerDocument);
        Assert.Equal(2u, copy.ChildElementCount);
        Assert.Equal(a.OuterHTML, copy.OuterHTML);
        Assert.True(a.IsEqualNode(copy));
        Assert.Same(doc, a.OwnerDocument);

        var p1 = doc.Id("p1");
        var kept = a.FirstChild;
        var adopted = other.AdoptNode(p1);
        Assert.Same(p1, adopted);
        Assert.Same(other, p1.OwnerDocument);
        Assert.Null(p1.ParentNode);
        Assert.Equal(1u, a.ChildElementCount);
        other.Body!.AppendChild(p1);
        Assert.Same(p1, other.QuerySelector("#p1"));
        Assert.Same(kept, p1);
        Assert.Equal("one", p1.TextContent);

        // appendChild of a node of another document adopts it.
        var p2 = doc.Id("p2");
        var text = p2.FirstChild!;
        other.Body.AppendChild(p2);
        Assert.Same(other, p2.OwnerDocument);
        Assert.Same(text, p2.FirstChild);
        Assert.Same(other, text.OwnerDocument);
        Assert.Equal(0u, a.ChildElementCount);
        Assert.Equal("NotSupportedError", new Action(() => other.AdoptNode(doc)).Name());
        Assert.Equal("NotSupportedError", new Action(() => other.ImportNode(doc, true)).Name());
    }

    [Fact]
    public void Attr_moves_with_its_element_and_can_be_adopted()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var other = doc.Implementation.CreateHTMLDocument(null);
        var a = doc.Id("a");
        var attr = a.GetAttributeNode("class")!;
        other.Body!.AppendChild(a);
        Assert.Same(attr, a.GetAttributeNode("class"));
        Assert.Equal("x y", attr.Value);
        Assert.Same(other, attr.OwnerDocument);
        var made = doc.CreateAttribute("data-q");
        made.Value = "1";
        var moved = other.AdoptNode(made);
        Assert.Same(made, moved);
        Assert.Same(other, made.OwnerDocument);
        a.SetAttributeNode(made);
        Assert.Equal("1", a.GetAttribute("data-q"));
        var imported = (Attr)doc.ImportNode(made, true);
        Assert.Equal("data-q", imported.Name);
        Assert.Equal("1", imported.Value);
        Assert.NotSame(made, imported);
    }

    [Fact]
    public void CloneNode_of_a_document_and_node_comparisons()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var clone = (Document)doc.CloneNode(true);
        Assert.NotSame(doc, clone);
        Assert.True(doc.IsEqualNode(clone));
        Assert.Equal(doc.DocumentElement!.OuterHTML, clone.DocumentElement!.OuterHTML);
        Assert.Equal("html", clone.Doctype!.Name);
        var shallow = (Document)doc.CloneNode(false);
        Assert.Null(shallow.DocumentElement);
        // Nodes of different documents are disconnected and ordered consistently.
        ushort ab = doc.Id("a").CompareDocumentPosition(clone.DocumentElement!);
        ushort ba = clone.DocumentElement!.CompareDocumentPosition(doc.Id("a"));
        Assert.NotEqual(0, ab & Node.DocumentPositionDisconnected);
        Assert.NotEqual(ab & (Node.DocumentPositionPreceding | Node.DocumentPositionFollowing), ba & (Node.DocumentPositionPreceding | Node.DocumentPositionFollowing));
        Assert.NotEqual(0, doc.Id("a").Attributes.Item(0)!.CompareDocumentPosition(doc.Id("a")) & Node.DocumentPositionContains);
    }

    [Fact]
    public void Lookups_follow_namespace_declarations()
    {
        var (_, doc, _, _) = DomFixture.Make();
        var root = doc.CreateElementNS("urn:a", "r");
        root.SetAttributeNS("http://www.w3.org/2000/xmlns/", "xmlns:q", "urn:q");
        var child = doc.CreateElementNS("urn:a", "c");
        root.AppendChild(child);
        Assert.Equal("urn:q", child.LookupNamespaceURI("q"));
        Assert.Equal("q", child.LookupPrefix("urn:q"));
        Assert.True(child.IsDefaultNamespace("urn:a"));
        Assert.False(child.IsDefaultNamespace("urn:q"));
        Assert.Equal("urn:q", root.GetAttributeNode("xmlns:q")!.LookupNamespaceURI("q"));
    }
}
