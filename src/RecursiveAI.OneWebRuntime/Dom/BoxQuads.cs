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
    /// Implements <c>getClientRects()</c> (CSSOM View §10): the border boxes of the elements the range selects whole, and the line fragments of the
    /// characters of its text nodes it covers, in tree order. A collapsed range inside text gives one empty-width rectangle at its position.
    /// Without a layout provider that measures text only the elements' boxes are reported.
    /// </summary>
    public virtual partial DOMRectList GetClientRects()
    {
        var rects = new List<DOMRect>();
        if (Ctx.Layout is { } p)
        {
            var raw = new List<LayoutRect>();
            foreach (Node n in SelectedElementsAndText())
            {
                if (n is Element e)
                {
                    p.GetClientRects(e.MNode, raw);
                }
                else if (n is Text t)
                {
                    int length = (int)t.Length;
                    int start = ReferenceEquals(n, StartContainer) ? (int)StartOffset : 0;
                    int end = ReferenceEquals(n, EndContainer) ? (int)EndOffset : length;
                    p.GetTextRects(t.MNode, start, end, raw);
                }
                else
                {
                    continue;
                }
                foreach (LayoutRect r in raw)
                {
                    rects.Add(DOMRect.From(r));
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

    // In tree order: the elements the range contains entirely, and the text nodes it touches (a text node holding a boundary, or lying between them).
    private IEnumerable<Node> SelectedElementsAndText()
    {
        var root = RangeRoot;
        var scope = Ctx.Wrap(CommonAncestorContainer.MNode) is { } common ? common.MNode : root;
        // A range inside one text node is that node alone: the walk must not scan the document for it.
        if (StartContainer is Text single && ReferenceEquals(StartContainer, EndContainer))
        {
            yield return single;
            yield break;
        }
        for (var n = scope; !n.IsNull; n = DomAlgorithms.Following(n, scope))
        {
            if (n.Kind == NodeKind.Element && Contained(n))
            {
                yield return Ctx.Wrap(n)!;
            }
            else if (n.Kind == NodeKind.Text && Ctx.Wrap(n) is Text text && (ReferenceEquals(text, StartContainer) || ReferenceEquals(text, EndContainer) || Contained(n)))
            {
                yield return text;
            }
        }
    }
}
