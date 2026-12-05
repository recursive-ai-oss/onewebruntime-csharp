using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneWebRuntime.Cssom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Element
{
    /// <summary>
    /// Implements <c>getBoxQuads(options)</c> (CSS Box Model Geometry): one quad per box fragment, in viewport coordinates, as axis-aligned
    /// rectangles of the fragment's border box (transforms are already in the client rectangles). <c>padding</c> and <c>content</c> shrink the
    /// first fragment by the box's borders and padding; <c>margin</c> gives the border box, because the layout provider reports no margins.
    /// Empty for an element without a box.
    /// </summary>
    public virtual partial IReadOnlyList<DOMQuad> GetBoxQuads(BoxQuadOptions? options)
    {
        var quads = new List<DOMQuad>();
        if (Layout is not { } p)
        {
            return quads;
        }
        var rects = new List<LayoutRect>();
        p.GetClientRects(MNode, rects);
        CSSBoxType box = options?.Box ?? CSSBoxType.Border;
        bool first = true;
        foreach (LayoutRect r in rects)
        {
            LayoutRect shown = r;
            if (first && box is CSSBoxType.Padding or CSSBoxType.Content && p.TryGetBoxMetrics(MNode, out BoxMetrics m))
            {
                shown = r.Inflate(-m.BorderLeft, -m.BorderTop, -m.BorderRight, -m.BorderBottom);
                if (box == CSSBoxType.Content)
                {
                    shown = shown.Inflate(-m.PaddingLeft, -m.PaddingTop, -m.PaddingRight, -m.PaddingBottom);
                }
            }
            first = false;
            quads.Add(DOMQuad.FromRect(new DOMRectInit { X = shown.X, Y = shown.Y, Width = shown.Width, Height = shown.Height }));
        }
        return quads;
    }
}

public partial class Text
{
    /// <summary>Implements <c>getBoxQuads(options)</c> for a text node: empty, because the layout provider reports no text fragments.</summary>
    public virtual partial IReadOnlyList<DOMQuad> GetBoxQuads(BoxQuadOptions? options) => [];
}

public partial class Document
{
    /// <summary>Implements <c>getBoxQuads(options)</c> for a document: the viewport as one quad, or none without a layout provider.</summary>
    public virtual partial IReadOnlyList<DOMQuad> GetBoxQuads(BoxQuadOptions? options) =>
        Ctx.Layout is { } p ? [DOMQuad.FromRect(new DOMRectInit { X = 0, Y = 0, Width = p.ViewportWidth, Height = p.ViewportHeight })] : [];
}

public partial class Range
{
    /// <summary>
    /// Implements <c>getClientRects()</c> (CSSOM View §10): the rectangles of the elements the range selects whole. Text fragments are not
    /// reported, because the layout provider has no text range query; a range inside one text node gives an empty list.
    /// </summary>
    public virtual partial DOMRectList GetClientRects()
    {
        var rects = new List<DOMRect>();
        if (Ctx.Layout is { } p)
        {
            foreach (Node n in SelectedElementsAndText())
            {
                if (n is Element e)
                {
                    var raw = new List<LayoutRect>();
                    p.GetClientRects(e.MNode, raw);
                    foreach (LayoutRect r in raw)
                    {
                        rects.Add(DOMRect.From(r));
                    }
                }
            }
        }
        return new DOMRectList(rects);
    }

    /// <summary>Implements <c>getBoundingClientRect()</c> (CSSOM View §10): the union of <see cref="GetClientRects"/>, all zero when there are none.</summary>
    public virtual partial DOMRect GetBoundingClientRect()
    {
        var list = GetClientRects();
        if (list.Length == 0)
        {
            return new DOMRect();
        }
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        for (uint i = 0; i < list.Length; i++)
        {
            DOMRect r = list.Item(i)!;
            left = System.Math.Min(left, r.Left);
            top = System.Math.Min(top, r.Top);
            right = System.Math.Max(right, r.Right);
            bottom = System.Math.Max(bottom, r.Bottom);
        }
        return new DOMRect(left, top, right - left, bottom - top);
    }

    // The nodes the range contains entirely, plus the elements that are its start or end container's children between the boundary offsets.
    private IEnumerable<Node> SelectedElementsAndText()
    {
        var root = RangeRoot;
        for (var n = root; !n.IsNull; n = DomAlgorithms.Following(n, root))
        {
            if (n.Kind == NodeKind.Element && Contained(n))
            {
                yield return Ctx.Wrap(n)!;
            }
        }
    }
}
