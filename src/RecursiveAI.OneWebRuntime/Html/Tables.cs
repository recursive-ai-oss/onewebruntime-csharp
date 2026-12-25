using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using DomException = RecursiveAI.OneWebRuntime.Dom.DomException;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;
using Node = RecursiveAI.OneWebRuntime.Dom.Node;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Helpers shared by the table interfaces (HTML §4.9).</summary>
internal static class TableParts
{
    public static bool IsHtml(MutableNode n, string local) =>
        n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Html && n.LocalName == local;

    public static bool IsAny(MutableNode n, string a, string b) => IsHtml(n, a) || IsHtml(n, b);

    /// <summary>The rows of <paramref name="table"/>: <c>tr</c> children of its thead, tbody and tfoot children, and its own, in the order of HTML §4.9.1.</summary>
    public static bool IsRowOf(MutableNode row, MutableNode table)
    {
        var parent = row.Parent;
        return IsHtml(row, "tr") && (parent == table || (!parent.IsNull && parent.Parent == table && (IsAny(parent, "thead", "tbody") || IsHtml(parent, "tfoot"))));
    }

    public static IEnumerable<MutableNode> RowsOf(MutableNode table)
    {
        // HTML §4.9.1 rows: the tr children of thead children first, then those of the table and its tbody children, then tfoot children.
        for (var c = table.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtml(c, "thead"))
            {
                foreach (var r in ChildrenNamed(c, "tr"))
                {
                    yield return r;
                }
            }
        }
        for (var c = table.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtml(c, "tr"))
            {
                yield return c;
            }
            else if (IsHtml(c, "tbody"))
            {
                foreach (var r in ChildrenNamed(c, "tr"))
                {
                    yield return r;
                }
            }
        }
        for (var c = table.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtml(c, "tfoot"))
            {
                foreach (var r in ChildrenNamed(c, "tr"))
                {
                    yield return r;
                }
            }
        }
    }

    public static IEnumerable<MutableNode> ChildrenNamed(MutableNode parent, string local)
    {
        for (var c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtml(c, local))
            {
                yield return c;
            }
        }
    }

    public static MutableNode FirstChildNamed(MutableNode parent, string local)
    {
        foreach (var c in ChildrenNamed(parent, local))
        {
            return c;
        }
        return default;
    }

    public static List<MutableNode> ToList(IEnumerable<MutableNode> items) => [.. items];

    public static Element Create(HTMLElement owner, string local) => owner.NodeDocument.CreateElement(local);

    public static T? As<T>(HTMLElement owner, MutableNode n)
        where T : Element => n.IsNull ? null : owner.Ctx.Wrap(n) as T;

    public static DomException IndexSize(string what) => new("The " + what + " index is out of range.", "IndexSizeError");

    /// <summary>The shared insertRow/insertCell step: validates the index against the item count, creates the element and places it.</summary>
    public static Element InsertAt(HTMLElement parent, List<MutableNode> items, int index, string local, string what)
    {
        if (index < -1 || index > items.Count)
        {
            throw IndexSize(what);
        }
        var created = Create(parent, local);
        if (index == -1 || index == items.Count)
        {
            parent.AppendChild(created);
        }
        else
        {
            var before = parent.Ctx.Wrap(items[index])!;
            before.ParentNode!.InsertBefore(created, before);
        }
        return created;
    }

    /// <summary>The shared deleteRow/deleteCell step: -1 removes the last item (nothing for an empty list); an index past the end throws.</summary>
    public static void DeleteAt(HTMLElement owner, List<MutableNode> items, int index, string what)
    {
        if (index < -1 || index >= items.Count)
        {
            throw IndexSize(what);
        }
        if (index == -1)
        {
            if (items.Count == 0)
            {
                return;
            }
            index = items.Count - 1;
        }
        var node = owner.Ctx.Wrap(items[index])!;
        node.ParentNode!.RemoveChild(node);
    }
}

/// <summary>The <c>table</c> element (HTML §4.9.1).</summary>
public partial class HTMLTableElement
{
    /// <summary>Implements <c>caption</c>: the first <c>caption</c> child. The setter replaces it, as the first child.</summary>
    protected virtual partial HTMLTableCaptionElement? CaptionCore
    {
        get => TableParts.As<HTMLTableCaptionElement>(this, TableParts.FirstChildNamed(MNode, "caption"));
        set
        {
            if (value is not null && value is not HTMLTableCaptionElement)
            {
                throw new DomException("The new caption is not a caption element.", "HierarchyRequestError");
            }
            DeleteCaption();
            if (value is not null)
            {
                InsertBefore(value, FirstChild);
            }
        }
    }

    /// <summary>Implements <c>tHead</c>: the first <c>thead</c> child. The setter replaces it, placed before the first child that is not a caption or column group.</summary>
    protected virtual partial HTMLTableSectionElement? THeadCore
    {
        get => TableParts.As<HTMLTableSectionElement>(this, TableParts.FirstChildNamed(MNode, "thead"));
        set
        {
            if (value is not null && !(value is HTMLTableSectionElement s && s.LocalName == "thead"))
            {
                throw new DomException("The new header is not a thead element.", "HierarchyRequestError");
            }
            DeleteTHead();
            if (value is not null)
            {
                InsertBefore(value, FirstChildAfterCaptionsAndColGroups());
            }
        }
    }

    /// <summary>Implements <c>tFoot</c>: the first <c>tfoot</c> child. The setter replaces it, appended as the last child.</summary>
    protected virtual partial HTMLTableSectionElement? TFootCore
    {
        get => TableParts.As<HTMLTableSectionElement>(this, TableParts.FirstChildNamed(MNode, "tfoot"));
        set
        {
            if (value is not null && !(value is HTMLTableSectionElement s && s.LocalName == "tfoot"))
            {
                throw new DomException("The new footer is not a tfoot element.", "HierarchyRequestError");
            }
            DeleteTFoot();
            if (value is not null)
            {
                AppendChild(value);
            }
        }
    }

    private HTMLCollection? _tBodies;
    private HTMLCollection? _rows;

    /// <summary>Implements <c>tBodies</c>: the live <c>tbody</c> children.</summary>
    public virtual partial HTMLCollection TBodies => _tBodies ??= LiveHtmlCollection.ForChildFilter(this, n => TableParts.IsHtml(n, "tbody"));

    /// <summary>Implements <c>rows</c>: the live rows, table head first, footer last.</summary>
    public virtual partial HTMLCollection Rows => _rows ??= LiveHtmlCollection.ForComputed(this, () => TableParts.ToList(TableParts.RowsOf(MNode)), n => TableParts.IsRowOf(n, MNode));

    private Node? FirstChildAfterCaptionsAndColGroups()
    {
        for (var c = MNode.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element && !TableParts.IsAny(c, "caption", "colgroup"))
            {
                return Ctx.Wrap(c);
            }
        }
        return null;
    }

    /// <summary>Implements <c>createCaption()</c>: the existing caption, or a new one as the first child.</summary>
    public virtual partial HTMLTableCaptionElement CreateCaption()
    {
        if (Caption is { } existing)
        {
            return existing;
        }
        var made = (HTMLTableCaptionElement)TableParts.Create(this, "caption");
        InsertBefore(made, FirstChild);
        return made;
    }

    /// <summary>Implements <c>deleteCaption()</c>.</summary>
    protected virtual partial void DeleteCaptionCore() => Caption?.Remove();

    /// <summary>Implements <c>createTHead()</c>: the existing head, or a new one before the first child that is not a caption or column group.</summary>
    public virtual partial HTMLTableSectionElement CreateTHead()
    {
        if (THead is { } existing)
        {
            return existing;
        }
        var made = (HTMLTableSectionElement)TableParts.Create(this, "thead");
        InsertBefore(made, FirstChildAfterCaptionsAndColGroups());
        return made;
    }

    /// <summary>Implements <c>deleteTHead()</c>.</summary>
    protected virtual partial void DeleteTHeadCore() => THead?.Remove();

    /// <summary>Implements <c>createTFoot()</c>: the existing footer, or a new one as the last child.</summary>
    public virtual partial HTMLTableSectionElement CreateTFoot()
    {
        if (TFoot is { } existing)
        {
            return existing;
        }
        var made = (HTMLTableSectionElement)TableParts.Create(this, "tfoot");
        AppendChild(made);
        return made;
    }

    /// <summary>Implements <c>deleteTFoot()</c>.</summary>
    protected virtual partial void DeleteTFootCore() => TFoot?.Remove();

    /// <summary>Implements <c>createTBody()</c>: a new body right after the last <c>tbody</c> child, or at the end.</summary>
    public virtual partial HTMLTableSectionElement CreateTBody()
    {
        var made = (HTMLTableSectionElement)TableParts.Create(this, "tbody");
        MutableNode last = default;
        foreach (var b in TableParts.ChildrenNamed(MNode, "tbody"))
        {
            last = b;
        }
        InsertBefore(made, last.IsNull ? null : Ctx.Wrap(last.NextSibling));
        return made;
    }

    /// <summary>Implements <c>insertRow(index)</c> (HTML §4.9.1): <c>-1</c> appends; an index past the row count throws <c>IndexSizeError</c>.</summary>
    public virtual partial HTMLTableRowElement InsertRow(int index)
    {
        var rows = TableParts.ToList(TableParts.RowsOf(MNode));
        if (index < -1 || index > rows.Count)
        {
            throw TableParts.IndexSize("row");
        }
        var row = (HTMLTableRowElement)TableParts.Create(this, "tr");
        if (rows.Count == 0)
        {
            var body = default(MutableNode);
            foreach (var b in TableParts.ChildrenNamed(MNode, "tbody"))
            {
                body = b;
            }
            if (body.IsNull)
            {
                var made = TableParts.Create(this, "tbody");
                AppendChild(made);
                made.AppendChild(row);
            }
            else
            {
                Ctx.Wrap(body)!.AppendChild(row);
            }
        }
        else if (index == -1 || index == rows.Count)
        {
            Ctx.Wrap(rows[^1].Parent)!.AppendChild(row);
        }
        else
        {
            var before = Ctx.Wrap(rows[index])!;
            before.ParentNode!.InsertBefore(row, before);
        }
        return row;
    }

    /// <summary>Implements <c>deleteRow(index)</c>: <c>-1</c> removes the last row.</summary>
    protected virtual partial void DeleteRowCore(int index) => TableParts.DeleteAt(this, TableParts.ToList(TableParts.RowsOf(MNode)), index, "row");
}

/// <summary>The <c>thead</c>, <c>tbody</c> and <c>tfoot</c> elements (HTML §4.9.6 to §4.9.8).</summary>
public partial class HTMLTableSectionElement
{
    private HTMLCollection? _rows;

    /// <summary>Implements <c>rows</c>: the live <c>tr</c> children.</summary>
    public virtual partial HTMLCollection Rows => _rows ??= LiveHtmlCollection.ForChildFilter(this, n => TableParts.IsHtml(n, "tr"));

    /// <summary>Implements <c>insertRow(index)</c>.</summary>
    public virtual partial HTMLTableRowElement InsertRow(int index) =>
        (HTMLTableRowElement)TableParts.InsertAt(this, TableParts.ToList(TableParts.ChildrenNamed(MNode, "tr")), index, "tr", "row");

    /// <summary>Implements <c>deleteRow(index)</c>.</summary>
    protected virtual partial void DeleteRowCore(int index) => TableParts.DeleteAt(this, TableParts.ToList(TableParts.ChildrenNamed(MNode, "tr")), index, "row");
}

/// <summary>The <c>tr</c> element (HTML §4.9.8).</summary>
public partial class HTMLTableRowElement
{
    private HTMLCollection? _cells;

    /// <summary>Implements <c>rowIndex</c>: the position among the rows of the nearest table ancestor, or -1.</summary>
    public virtual partial int RowIndex
    {
        get
        {
            for (var p = MNode.Parent; !p.IsNull; p = p.Parent)
            {
                if (TableParts.IsHtml(p, "table"))
                {
                    int i = 0;
                    foreach (var r in TableParts.RowsOf(p))
                    {
                        if (r == MNode)
                        {
                            return i;
                        }
                        i++;
                    }
                    return -1;
                }
            }
            return -1;
        }
    }

    /// <summary>Implements <c>sectionRowIndex</c>: the position among the rows of the parent section (or table), or -1.</summary>
    public virtual partial int SectionRowIndex
    {
        get
        {
            var parent = MNode.Parent;
            if (parent.IsNull)
            {
                return -1;
            }
            if (TableParts.IsHtml(parent, "table"))
            {
                return RowIndex;
            }
            if (!(TableParts.IsHtml(parent, "thead") || TableParts.IsHtml(parent, "tbody") || TableParts.IsHtml(parent, "tfoot")))
            {
                return -1;
            }
            int i = 0;
            foreach (var r in TableParts.ChildrenNamed(parent, "tr"))
            {
                if (r == MNode)
                {
                    return i;
                }
                i++;
            }
            return -1;
        }
    }

    /// <summary>Implements <c>cells</c>: the live <c>td</c> and <c>th</c> children.</summary>
    public virtual partial HTMLCollection Cells => _cells ??= LiveHtmlCollection.ForChildFilter(this, n => TableParts.IsAny(n, "td", "th"));

    private List<MutableNode> CellNodes()
    {
        var list = new List<MutableNode>();
        for (var c = MNode.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (TableParts.IsAny(c, "td", "th"))
            {
                list.Add(c);
            }
        }
        return list;
    }

    /// <summary>Implements <c>insertCell(index)</c>: appends a <c>td</c> for <c>-1</c>.</summary>
    public virtual partial HTMLTableCellElement InsertCell(int index) => (HTMLTableCellElement)TableParts.InsertAt(this, CellNodes(), index, "td", "cell");

    /// <summary>Implements <c>deleteCell(index)</c>.</summary>
    protected virtual partial void DeleteCellCore(int index) => TableParts.DeleteAt(this, CellNodes(), index, "cell");
}

/// <summary>The <c>td</c> and <c>th</c> elements (HTML §4.9.9 and §4.9.10).</summary>
public partial class HTMLTableCellElement
{
    /// <summary>Implements <c>cellIndex</c>: the position among the cells of the parent <c>tr</c>, or -1.</summary>
    public virtual partial int CellIndex
    {
        get
        {
            if (!TableParts.IsHtml(MNode.Parent, "tr"))
            {
                return -1;
            }
            int i = 0;
            for (var c = MNode.Parent.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c == MNode)
                {
                    return i;
                }
                if (TableParts.IsAny(c, "td", "th"))
                {
                    i++;
                }
            }
            return -1;
        }
    }
}
