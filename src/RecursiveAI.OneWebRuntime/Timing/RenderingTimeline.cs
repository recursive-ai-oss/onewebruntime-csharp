using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Timing;

// Paint Timing, Largest Contentful Paint and Layout Instability, looked at after a rendering update. Once the first contentful paint is
// recorded and nobody watches the other two, an update costs two flag checks. They watch only from the moment somebody observes them.
//
// A frame of an animation that changes only transforms or opacity is not looked at: no box moves in the layout, and Chrome reports no paint
// for it. The one exception kept is an element the last look found at opacity 0.
//
// A look for the other two visits every node of the document. A large page that changes a little in every frame (an animation, content
// streaming in) would spend most of its time on that, so in a large document the looks are spaced out: what happens in between is seen by
// the next look, which a requested frame makes sure of.
internal sealed class RenderingTimeline(ScriptingContext context)
{
    // Layout Instability: a move below this many CSS pixels is not a shift, and one this soon after input is the input's.
    private const double MoveThreshold = 3;
    private const double RecentInput = 500;

    // Beyond this many moved boxes the area is taken from their bounds: the exact union costs the square of their number.
    private const int MaxExactUnion = 256;

    // Below this many nodes a look is cheap enough for every update. Above it, the next one waits a millisecond for each NodesPerMillisecond
    // nodes, which keeps looking to a few percent of the page's time, and never longer than MaxGap.
    private const int SmallDocument = 2000;
    private const int NodesPerMillisecond = 20;
    private const double MaxGap = 500;

    private double _nextLook;
    // When the first change that no look has seen yet was rendered.
    private double? _unseenSince;
    private int _nodes;

    private bool _painted;
    private bool _contentful;
    private double _contentfulAt;
    private long _paintVersion = -1;
    private readonly List<LayoutRect> _rects = [];

    private bool _watchLargest;
    private long _largestVersion = -1;
    private double _largest;
    private bool _reportedLargest;
    private HashSet<ulong>? _seen;
    // The blocks of the text a look finds, kept from one look to the next.
    private Dictionary<ulong, (MutableNode Block, LayoutRect Area)>? _texts;
    // What the last look found at opacity 0, and whether an animation gave it that.
    private readonly Dictionary<ulong, (MutableNode Node, bool Animated)> _faded = [];

    private bool _watchShifts;
    private long _shiftVersion = -1;
    private (double X, double Y) _scroll;
    private Dictionary<ulong, Box>? _boxes;
    private Dictionary<ulong, Box>? _spare;

    /// <summary>How many times the document was walked for entries; tests use it to show that an unchanged page is not walked.</summary>
    internal long Walks { get; private set; }

    internal void Forget(ulong key) => _seen?.Remove(key);

    private readonly record struct Box(MutableNode Node, int X, int Y, LayoutRect Rect);

    private Document? Doc => context.DocumentObject;

    // As rendering sees it: none while render-blocking style sheets load, so nothing counts as painted before them.
    private ILayoutProvider? Layout => context.Dom?.Services.RenderingProvider;

    /// <summary>Somebody wants entries of this type: look from here on, and at what is on screen now.</summary>
    internal void Watch(string type)
    {
        if (type == "largest-contentful-paint" && !_watchLargest)
        {
            _watchLargest = true;
            _seen = [];
            _nextLook = 0;
        }
        else if (type == "layout-shift" && !_watchShifts)
        {
            _watchShifts = true;
            _boxes = [];
            _spare = [];
            _nextLook = 0;
        }
        else if (type != "paint")
        {
            return;
        }

        if (!_contentful || type != "paint")
        {
            context.Dom?.Services.RequestFrame();
        }
    }

    /// <summary>One rendering update has been made.</summary>
    internal void Rendered()
    {
        if (_contentful && !_watchLargest && !_watchShifts)
        {
            return;
        }

        // An empty document (the first about:blank of a window, for one) has nothing to paint and needs no layout for this.
        if (Doc?.Body is not { } body || body.MNode.FirstChild.IsNull || Layout is not { } layout)
        {
            return;
        }

        double now = context.Environment.HighResNow();
        if (!_contentful && layout.Version != _paintVersion)
        {
            _paintVersion = layout.Version;
            LookForFirstPaint(layout, now);
        }

        long version = layout.LayoutOnlyVersion;
        bool shifts = _watchShifts && version != _shiftVersion;
        bool largest = _watchLargest && _contentful && (version != _largestVersion || FadedIn(layout));
        if (!shifts && !largest)
        {
            return;
        }

        if (now < _nextLook)
        {
            _unseenSince ??= now;
            context.Dom!.Services.RequestFrame();
            return;
        }

        Walks++;
        double changed = _unseenSince ?? now;
        _unseenSince = null;
        _nodes = 0;
        if (shifts)
        {
            _shiftVersion = version;
            LookForShifts(layout, changed);
        }

        if (largest)
        {
            _largestVersion = version;
            LookForLargest(layout, now);
        }

        _nextLook = _nodes < SmallDocument ? now : now + Math.Min(MaxGap, _nodes / (double)NodesPerMillisecond);
    }

    private void LookForFirstPaint(ILayoutProvider layout, double now)
    {
        bool contentful = false;
        var walk = new Walk(Doc!.MNode);
        while (!contentful && walk.Next(out MutableNode node))
        {
            contentful = node.Kind == RecursiveAI.OneHtml.NodeKind.Text ? TextArea(layout, node, out _) > 0 : Picture(layout, node, out _) > 0;
        }

        if (!_painted && (contentful || HasBackground(Doc.Body!) || (Doc.DocumentElement is { } root && HasBackground(root))))
        {
            _painted = true;
            context.GlobalPerformance.AddRenderingEntry(PerformancePaintTiming.Make("first-paint", now));
        }

        if (contentful)
        {
            _contentful = true;
            _contentfulAt = now;
            context.GlobalPerformance.AddRenderingEntry(PerformancePaintTiming.Make("first-contentful-paint", now));
        }
    }

    // Largest Contentful Paint §4: images, and blocks by the text they hold; each element counts when it is first painted.
    private void LookForLargest(ILayoutProvider layout, double now)
    {
        // The specification stops at the first input or scroll.
        if (context.Dom!.Activation.HasSticky || layout.ViewportScrollX != 0 || layout.ViewportScrollY != 0)
        {
            _watchLargest = false;
            return;
        }

        _faded.Clear();
        Dictionary<ulong, (MutableNode Block, LayoutRect Area)> texts = _texts ??= [];
        texts.Clear();
        MutableNode best = default;
        double bestSize = _largest;
        string bestUrl = "";
        var walk = new Walk(Doc!.MNode);
        int visited = 0;
        while (walk.Next(out MutableNode node))
        {
            visited++;
            if (node.Kind == RecursiveAI.OneHtml.NodeKind.Text)
            {
                // Text that was painted once is no candidate again.
                if (_seen!.Contains(node.Key) || node.Parent is not { IsNull: false } parent || TextArea(layout, node, out LayoutRect area) <= 0)
                {
                    continue;
                }

                _seen.Add(node.Key);

                MutableNode block = BlockOf(parent);
                texts[block.Key] = texts.TryGetValue(block.Key, out var had) ? (block, Union(had.Area, area)) : (block, area);
            }
            else if (!_seen!.Contains(node.Key))
            {
                double size = Picture(layout, node, out string url);
                if (size > 0)
                {
                    _seen.Add(node.Key);
                    // An image covering the whole viewport is taken for a background.
                    if (size > bestSize && size < layout.ViewportWidth * layout.ViewportHeight && !Placeholder(url, size))
                    {
                        (best, bestSize, bestUrl) = (node, size, url);
                    }
                }
            }
        }

        _nodes = Math.Max(_nodes, visited);
        foreach ((ulong key, (MutableNode block, LayoutRect area)) in texts)
        {
            double size = area.Width * area.Height;
            if (_seen!.Add(key) && size > bestSize)
            {
                (best, bestSize, bestUrl) = (block, size, "");
            }
        }

        if (best.IsNull || context.Dom!.Wrap(best) is not Element element)
        {
            return;
        }

        _largest = bestSize;
        double loaded = bestUrl.Length > 0 ? context.GlobalPerformance.ResourceNamed(bestUrl)?.ResponseEnd ?? 0 : 0;
        // What was on screen before anybody watched was painted no earlier than the first contentful paint, or when its bytes arrived.
        double painted = _reportedLargest ? now : Math.Max(_contentfulAt, loaded);
        _reportedLargest = true;
        context.GlobalPerformance.AddRenderingEntry(LargestContentfulPaint.Make(element, painted, loaded, bestSize, bestUrl));
    }

    // Layout Instability §4: a box that starts somewhere else than it did in the last frame, although nothing asked for it.
    private void LookForShifts(ILayoutProvider layout, double now)
    {
        Dictionary<ulong, Box> previous = _boxes!;
        Dictionary<ulong, Box> current = _spare!;
        current.Clear();
        (double X, double Y) scroll = (layout.ViewportScrollX, layout.ViewportScrollY);
        // Scrolling moves what is stuck to the viewport; such a frame only takes new positions.
        bool compare = scroll == _scroll && previous.Count > 0;
        _scroll = scroll;
        var viewport = new LayoutRect(0, 0, layout.ViewportWidth, layout.ViewportHeight);
        List<(MutableNode Node, LayoutRect Was, LayoutRect Is)>? moved = null;
        double distance = 0;
        var walk = new Walk(Doc!.MNode);
        int visited = 0;
        while (walk.Next(out MutableNode node))
        {
            visited++;
            if (node.Kind != RecursiveAI.OneHtml.NodeKind.Element || !layout.HasBox(node))
            {
                continue;
            }

            // Offsets rather than client rects: transforms and scrolling do not shift layout.
            (int x, int y) = (layout.OffsetLeft(node), layout.OffsetTop(node));
            for (MutableNode up = layout.OffsetParent(node); !up.IsNull; up = layout.OffsetParent(up))
            {
                // The offset parent is an ancestor, so the walk has nearly always placed it already.
                if (current.TryGetValue(up.Key, out Box placed))
                {
                    x += placed.X;
                    y += placed.Y;
                    break;
                }

                x += layout.OffsetLeft(up);
                y += layout.OffsetTop(up);
            }

            var box = new Box(node, x, y, layout.GetBoundingClientRect(node));
            current[node.Key] = box;
            if (!compare || !previous.TryGetValue(node.Key, out Box was))
            {
                continue;
            }

            double by = Math.Max(Math.Abs((double)x - was.X), Math.Abs((double)y - was.Y));
            if (by < MoveThreshold || node.LocalName is "html" or "body")
            {
                continue;
            }

            LayoutRect before = Clip(was.Rect, viewport), after = Clip(box.Rect, viewport);
            if ((before.Width * before.Height > 0 || after.Width * after.Height > 0) && Visible(layout, node))
            {
                (moved ??= []).Add((node, before, after));
                distance = Math.Max(distance, by);
            }
        }

        (_boxes, _spare) = (current, previous);
        _nodes = Math.Max(_nodes, visited);
        if (moved is null || viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        var areas = new List<LayoutRect>(moved.Count * 2);
        foreach ((_, LayoutRect was, LayoutRect @is) in moved)
        {
            areas.Add(was);
            areas.Add(@is);
        }

        double impact = Math.Min(1, UnionArea(areas) / (viewport.Width * viewport.Height));
        double value = impact * Math.Min(1, distance / Math.Max(viewport.Width, viewport.Height));
        if (value <= 0)
        {
            return;
        }

        double input = context.Dom!.Activation.LastActivation;
        double lastInput = double.IsNegativeInfinity(input) ? 0 : context.Environment.RelativeToOrigin(input);
        bool recent = !double.IsNegativeInfinity(input) && now - lastInput < RecentInput;
        // The five largest movers are named.
        moved.Sort(static (a, b) => (b.Is.Width * b.Is.Height).CompareTo(a.Is.Width * a.Is.Height));
        var sources = new List<LayoutShiftAttribution>();
        for (int i = 0; i < moved.Count && sources.Count < 5; i++)
        {
            sources.Add(LayoutShiftAttribution.Make(context.Dom.Wrap(moved[i].Node), Rect(moved[i].Was), Rect(moved[i].Is)));
        }

        context.GlobalPerformance.AddRenderingEntry(LayoutShift.Make(now, value, recent, lastInput, sources));
    }

    private static DOMRectReadOnly Rect(LayoutRect r) => new(r.X, r.Y, r.Width, r.Height);

    // The area the rectangles cover together: a sweep over the vertical edges.
    private static double UnionArea(List<LayoutRect> rects)
    {
        rects.RemoveAll(static r => r.Width <= 0 || r.Height <= 0);
        if (rects.Count == 0)
        {
            return 0;
        }

        if (rects.Count > MaxExactUnion)
        {
            LayoutRect all = rects[0];
            foreach (LayoutRect r in rects)
            {
                all = Union(all, r);
            }

            return all.Width * all.Height;
        }

        var edges = new List<double>(rects.Count * 2);
        foreach (LayoutRect r in rects)
        {
            edges.Add(r.X);
            edges.Add(r.X + r.Width);
        }

        edges.Sort();
        rects.Sort(static (a, b) => a.Y.CompareTo(b.Y));
        double area = 0;
        for (int i = 1; i < edges.Count; i++)
        {
            double left = edges[i - 1], width = edges[i] - left;
            if (width <= 0)
            {
                continue;
            }

            double covered = 0, to = double.NegativeInfinity;
            foreach (LayoutRect r in rects)
            {
                if (r.X <= left && r.X + r.Width >= edges[i] && r.Y + r.Height > to)
                {
                    covered += r.Y + r.Height - Math.Max(r.Y, to);
                    to = r.Y + r.Height;
                }
            }

            area += covered * width;
        }

        return area;
    }

    private static LayoutRect Union(LayoutRect a, LayoutRect b)
    {
        double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new LayoutRect(x, y, Math.Max(a.X + a.Width, b.X + b.Width) - x, Math.Max(a.Y + a.Height, b.Y + b.Height) - y);
    }

    private static LayoutRect Clip(LayoutRect r, LayoutRect to)
    {
        double x = Math.Max(r.X, to.X), y = Math.Max(r.Y, to.Y);
        return new LayoutRect(x, y, Math.Max(0, Math.Min(r.X + r.Width, to.X + to.Width) - x), Math.Max(0, Math.Min(r.Y + r.Height, to.Y + to.Height) - y));
    }

    // The visible area of a text node inside the viewport.
    private double TextArea(ILayoutProvider layout, MutableNode text, out LayoutRect area)
    {
        area = default;
        if (text.Parent is not { IsNull: false } parent || !layout.HasBox(parent))
        {
            return 0;
        }

        if (layout is ITextRectLayout direct)
        {
            if (!direct.TryGetTextRects(text, _rects))
            {
                return 0;
            }
        }
        // The data is a new string at every read, so text that has no box to be painted in is left unread.
        else if (text.Data is not { } data || string.IsNullOrWhiteSpace(data) || !layout.TryGetRangeClientRects(text, 0, text, data.Length, _rects))
        {
            return 0;
        }

        var viewport = new LayoutRect(0, 0, layout.ViewportWidth, layout.ViewportHeight);
        bool any = false;
        foreach (LayoutRect r in _rects)
        {
            LayoutRect seen = Clip(r, viewport);
            if (seen.Width > 0 && seen.Height > 0)
            {
                area = any ? Union(area, seen) : seen;
                any = true;
            }
        }

        return any && Visible(layout, parent) ? area.Width * area.Height : 0;
    }

    // The painted area of a loaded image, a canvas, a video's poster or an inline SVG; 0 for anything else.
    private double Picture(ILayoutProvider layout, MutableNode node, out string url)
    {
        url = "";
        if (node.Kind != RecursiveAI.OneHtml.NodeKind.Element || node.LocalName is not ("img" or "canvas" or "svg" or "video") || !layout.HasBox(node))
        {
            return 0;
        }

        LayoutRect seen = Clip(layout.GetBoundingClientRect(node), new LayoutRect(0, 0, layout.ViewportWidth, layout.ViewportHeight));
        double size = seen.Width * seen.Height;
        if (size <= 0 || !Visible(layout, node))
        {
            return 0;
        }

        switch (context.Dom!.Wrap(node))
        {
            case HTMLImageElement image:
                if (!image.Complete || image.NaturalWidth == 0)
                {
                    return 0;
                }

                url = image.CurrentSrc;
                // An image shown larger than it is counts for its own pixels.
                return Math.Min(size, (double)image.NaturalWidth * image.NaturalHeight);
            case HTMLVideoElement video:
                url = video.Poster;
                return url.Length > 0 ? size : 0;
            case HTMLCanvasElement canvas:
                return canvas.HasContext ? size : 0;
            default:
                return size;
        }
    }

    // A picture of under 0.05 bits for each pixel it covers is a placeholder or a plain fill, not content (observed in Chrome).
    private bool Placeholder(string url, double area) =>
        url.Length > 0 && context.GlobalPerformance.ResourceNamed(url) is { EncodedBodySize: > 0 } resource && resource.EncodedBodySize * 8 / area < 0.05;

    // Neither hidden by visibility nor inside something of no opacity. Asked of layout, which needs no style object for the answer:
    // text that is hidden is asked about again at every look.
    private bool Visible(ILayoutProvider layout, MutableNode node)
    {
        if (layout.CheckVisibility(node, new LayoutVisibilityOptions(CheckOpacity: true, CheckVisibilityCss: true, ContentVisibilityAuto: false)))
        {
            return true;
        }

        // What only opacity hides an animation may fade in: remember the outermost element that hides it.
        if (layout.CheckVisibility(node, new LayoutVisibilityOptions(CheckOpacity: false, CheckVisibilityCss: true, ContentVisibilityAuto: false)))
        {
            var opacity = new LayoutVisibilityOptions(CheckOpacity: true, CheckVisibilityCss: false, ContentVisibilityAuto: false);
            MutableNode faded = default;
            for (MutableNode up = node; !up.IsNull && up.Kind == RecursiveAI.OneHtml.NodeKind.Element && !layout.CheckVisibility(up, opacity); up = up.Parent)
            {
                if (layout.HasBox(up))
                {
                    faded = up;
                }
            }

            if (!faded.IsNull)
            {
                _faded[faded.Key] = (faded, (layout as IAnimationLayout)?.GetAnimatedValue(faded, null, "opacity") is not null);
            }
        }

        return false;
    }

    private bool FadedIn(ILayoutProvider layout)
    {
        if (_faded.Count == 0 || layout is not IAnimationLayout animations)
        {
            return false;
        }

        foreach ((MutableNode node, bool animated) in _faded.Values)
        {
            string? opacity = animations.GetAnimatedValue(node, null, "opacity");
            // An animation that has ended gives the element back its own opacity.
            if (opacity is null ? animated : opacity != "0")
            {
                return true;
            }
        }

        return false;
    }

    private bool HasBackground(Element element) =>
        context.WindowObject.GetComputedStyle(element, null) is var style
        && (style.GetPropertyValue("background-color") is not ("rgba(0, 0, 0, 0)" or "transparent" or "") || style.GetPropertyValue("background-image") is not ("none" or ""));

    private MutableNode BlockOf(MutableNode element)
    {
        MutableNode node = element;
        while (node.Parent is { IsNull: false, Kind: RecursiveAI.OneHtml.NodeKind.Element } parent && context.Dom!.Wrap(node) is Element e
            && context.WindowObject.GetComputedStyle(e, null).GetPropertyValue("display") is "inline" or "contents")
        {
            node = parent;
        }

        return node;
    }

    // Document order without recursion.
    private struct Walk(MutableNode start)
    {
        private readonly ulong _root = start.Key;
        private MutableNode _at = start;

        public bool Next(out MutableNode node)
        {
            MutableNode next = _at.FirstChild;
            // What is never rendered holds nothing to look at.
            if (!_at.IsNull && _at.Kind == RecursiveAI.OneHtml.NodeKind.Element && _at.LocalName is "head" or "script" or "style" or "template" or "svg")
            {
                next = default;
            }

            for (MutableNode from = _at; next.IsNull && !from.IsNull && from.Key != _root; from = from.Parent)
            {
                next = from.NextSibling;
            }

            node = next;
            if (next.IsNull)
            {
                return false;
            }

            _at = next;
            return true;
        }
    }
}
