using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.PlatformTests;

/// <summary>DOM Standard behaviour every backend must show: tree edits, queries, attributes, identity.</summary>
public static class DomTests
{
    /// <summary>The tests of this area.</summary>
    public static IEnumerable<PlatformTest> All { get; } =
    [
        new("dom.tree_edit_and_queries", true, TreeEditAndQueries),
        new("dom.attributes_and_class_list", true, AttributesAndClassList),
        new("dom.text_and_element_kinds", true, TextAndElementKinds),
        new("dom.identity", true, Identity),
        new("dom.errors_are_exceptions", true, ErrorsAreExceptions),
    ];

    private static Task TreeEditAndQueries(IPlatformFixture f)
    {
        Document doc = f.Document;
        Element a = doc.GetElementById("a")!;
        Check.Same(a, doc.QuerySelector("div.x"), "querySelector finds the element getElementById found");
        Element p3 = doc.CreateElement("p");
        p3.Id = "p3";
        p3.TextContent = "three";
        a.AppendChild(p3);
        Check.Same(p3, a.LastElementChild, "lastElementChild is the appended element");
        Check.Equal("three", a.LastElementChild!.TextContent!, "textContent");
        Element hr = doc.CreateElement("hr");
        a.InsertBefore(hr, p3);
        Check.Same(hr, p3.PreviousSibling, "insertBefore puts the node before the reference");
        Check.Equal(4u, a.Children.Length, "children after two inserts");
        NodeList all = a.QuerySelectorAll("p");
        Check.Equal(3u, all.Length, "querySelectorAll count");
        Check.Same(p3, all[2], "the third p");
        a.RemoveChild(hr);
        Check.True(hr.ParentNode is null, "a removed node has no parent");
        Check.Equal(3u, a.Children.Length, "children after remove");
        Check.True(doc.GetElementById("p3") is not null, "the new element is reachable by id from the document");
        return Task.CompletedTask;
    }

    private static Task AttributesAndClassList(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        Check.Equal("x y", a.GetAttribute("class")!, "class attribute");
        a.SetAttribute("data-n", "7");
        Check.True(a.HasAttribute("data-n"), "hasAttribute");
        Check.Equal("7", a.GetAttribute("data-n")!, "getAttribute");
        a.RemoveAttribute("data-n");
        Check.True(!a.HasAttribute("data-n"), "removeAttribute");
        Check.True(a.GetAttribute("data-n") is null, "a missing attribute reads as null");
        a.ClassList.Add("z");
        Check.True(a.ClassList.Contains("z"), "classList.contains");
        Check.Equal("x y z", a.ClassName, "className follows classList");
        Check.True(!a.ClassList.Toggle("z"), "toggle removes a present token");
        Check.Equal("x y", a.ClassName, "className after toggle");
        return Task.CompletedTask;
    }

    private static Task TextAndElementKinds(IPlatformFixture f)
    {
        Document doc = f.Document;
        Text text = doc.CreateTextNode("hello");
        Check.Equal(Node.TextNode, text.NodeType, "text nodeType");
        Check.Equal("#text", text.NodeName, "text nodeName");
        Element input = doc.CreateElement("input");
        HTMLInputElement typed = input as HTMLInputElement ?? throw new CheckFailedException("createElement('input') is an HTMLInputElement");
        typed.Value = "typed";
        Check.Equal("typed", typed.Value, "input value round trip");
        Check.Equal("INPUT", input.TagName, "tagName is upper case for HTML elements");
        Check.Equal(Node.ElementNode, input.NodeType, "element nodeType");
        return Task.CompletedTask;
    }

    private static Task Identity(IPlatformFixture f)
    {
        Document doc = f.Document;
        Element a = doc.GetElementById("a")!;
        Element p1 = doc.GetElementById("p1")!;
        Check.Same(a, p1.ParentNode, "parentNode of p1 is the same object as a");
        Check.Same(a, a.FirstChild!.ParentElement, "parentElement of the first child");
        Check.Same(p1, a.FirstElementChild, "first element child");
        Check.Same(doc, a.OwnerDocument, "ownerDocument");
        Check.Same(a.ChildNodes, a.ChildNodes, "a live collection is one object");
        return Task.CompletedTask;
    }

    private static Task ErrorsAreExceptions(IPlatformFixture f)
    {
        Element a = f.Document.GetElementById("a")!;
        Check.Throws(() => a.RemoveChild(f.Document.CreateElement("i")), "removing a node that is not a child (NotFoundError)");
        try
        {
            a.AppendChild(a);
        }
        catch (DomException e)
        {
            // DOM 4.2.3 pre-insert validity: a node cannot be inserted into itself.
            Check.Equal("HierarchyRequestError", e.Name, "the exception's name");
            return Task.CompletedTask;
        }
        throw new CheckFailedException("appending a node to itself did not throw a DomException");
    }
}
