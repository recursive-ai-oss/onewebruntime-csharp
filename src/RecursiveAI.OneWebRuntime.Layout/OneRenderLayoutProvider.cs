using System;
using System.Collections.Generic;
using OneRender;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using OrRect = OneRender.Layout.Rect;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// Makes <see cref="ILayoutProvider"/>s over OneRender: set <see cref="WebHost.Layout"/> to an instance and every document of the host
/// that needs layout gets a <see cref="OneRenderLayoutProvider"/> following its mutable tree.
/// </summary>
/// <remarks>
/// The factory carries what OneRender needs and the web platform does not: the viewport size, the device pixel ratio, fonts and how
/// style sheets are read. When <see cref="Media"/> is set, the provider keeps its width, height and device pixel ratio in step, so
/// <c>matchMedia</c> and layout agree on the viewport. Not thread-safe; event-loop thread only.
/// </remarks>
public sealed class OneRenderLayoutFactory : ILayoutProviderFactory
{
    /// <summary>The layout viewport width in CSS pixels. Default 800.</summary>
    public double ViewportWidth { get; init; } = 800;

    /// <summary>The layout viewport height in CSS pixels. Default 600.</summary>
    public double ViewportHeight { get; init; } = 600;

    /// <summary>Device pixels per CSS pixel. Default 1.</summary>
    public double DevicePixelRatio { get; init; } = 1;

    /// <summary>The window's horizontal distance from the screen's origin in CSS pixels; <c>screenX</c> of input events adds it to the viewport position. Default 0.</summary>
    public double ScreenOffsetX { get; init; }

    /// <summary>The window's vertical distance from the screen's origin in CSS pixels; see <see cref="ScreenOffsetX"/>.</summary>
    public double ScreenOffsetY { get; init; }

    /// <summary>Reads the bytes of a linked style sheet by absolute URL, synchronously (style is built in one step); null answers "not found". Default: no linked sheets load.</summary>
    public Func<string, byte[]?>? StylesheetBytes { get; init; }

    /// <summary>Where images and the natural sizes of replaced elements come from (<c>background-image</c>, <c>img</c>); paint with the same store as the image resolver. Default: no images.</summary>
    public OneRender.Image.ImageStore? Images { get; init; }

    /// <summary>The fonts text is measured and drawn with. Default: the faces packaged with OneRender.</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>The scroll bars the layout reserves room for. Default classic bars.</summary>
    public ScrollbarMode Scrollbars { get; init; } = ScrollbarMode.Classic;

    /// <summary>The host's media environment to keep in step with the viewport; null leaves it alone.</summary>
    public MediaEnvironment? Media { get; init; }

    /// <summary>The provider made last, so a host can paint it and feed it input through <see cref="OneRenderLayoutProvider.Page"/>.</summary>
    public OneRenderLayoutProvider? Current { get; private set; }

    /// <summary>Raised when a provider is made.</summary>
    public event Action<OneRenderLayoutProvider>? Created;

    /// <inheritdoc/>
    public ILayoutProvider Create(MutableDocument document, Uri documentUrl)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(documentUrl);
        var options = new HtmlPageOptions(Fonts ?? FontProviders.CreateDefault())
        {
            ViewportWidth = ViewportWidth,
            ViewportHeight = ViewportHeight,
            DevicePixelRatio = DevicePixelRatio,
            BaseUrl = documentUrl.IsAbsoluteUri && documentUrl.Scheme != "about" ? documentUrl.AbsoluteUri : null,
            StylesheetBytes = StylesheetBytes,
            Scrollbars = Scrollbars,
            Images = Images,
            Replaced = Images,
        };
        var provider = new OneRenderLayoutProvider(InteractivePage.Create(document, options), Media);
        provider.ScreenOffsetX = ScreenOffsetX;
        provider.ScreenOffsetY = ScreenOffsetY;
        Current = provider;
        Created?.Invoke(provider);
        return provider;
    }
}

/// <summary>
/// The layout of one document on OneRender's <see cref="InteractivePage"/>. Every query commits the document's pending edits and
/// brings the page up to date first (CSSOM View §6 "update style and layout"); the page itself stays available for painting and input.
/// </summary>
public sealed class OneRenderLayoutProvider : ILayoutProvider, IInputLayout
{
    private readonly InteractivePage _page;
    private readonly MediaEnvironment? _media;
    private readonly List<LayoutRect> _scratch = [];
    private long _version;

    internal OneRenderLayoutProvider(InteractivePage page, MediaEnvironment? media)
    {
        _page = page;
        _media = media;
        SyncMedia();
    }

    /// <summary>The interactive page that lays the document out: paint it with <c>Repaint</c> or <c>Page.Paint</c>, and give it pointer, key and wheel input.</summary>
    public InteractivePage Page => _page;

    /// <inheritdoc/>
    public event Action? Changed;

    /// <summary>Changes the viewport size; a <c>resize</c> event and the observers follow in the next rendering update.</summary>
    /// <param name="width">Width in CSS pixels, 1 to <see cref="InteractivePage.MaxViewportSize"/>.</param>
    /// <param name="height">Height in CSS pixels.</param>
    public void Resize(double width, double height)
    {
        _page.Resize(width, height);
        Touched();
    }

    /// <summary>Changes the device pixel ratio.</summary>
    /// <param name="devicePixelRatio">Device pixels per CSS pixel, above 0.</param>
    public void SetDevicePixelRatio(double devicePixelRatio)
    {
        _page.SetDevicePixelRatio(devicePixelRatio);
        Touched();
    }

    /// <summary>Tells the document that the host changed the page behind its back (scrolled it with a wheel event, say), so the next rendering update looks again.</summary>
    public void Touched()
    {
        _version++;
        SyncMedia();
        Changed?.Invoke();
    }

    private void SyncMedia()
    {
        if (_media is { } m && (m.Features.Width != _page.ViewportWidth || m.Features.Height != _page.ViewportHeight || m.Features.DevicePixelRatio != _page.DevicePixelRatio))
        {
            m.Features = m.Features with { Width = _page.ViewportWidth, Height = _page.ViewportHeight, DevicePixelRatio = _page.DevicePixelRatio };
        }
    }

    /// <inheritdoc/>
    public double ViewportWidth => _page.ViewportWidth;

    /// <inheritdoc/>
    public double ViewportHeight => _page.ViewportHeight;

    /// <inheritdoc/>
    public double DevicePixelRatio => _page.DevicePixelRatio;

    /// <inheritdoc/>
    public double ViewportScrollX
    {
        get
        {
            Sync();
            return _page.Scroll.ViewportX;
        }
    }

    /// <inheritdoc/>
    public double ViewportScrollY
    {
        get
        {
            Sync();
            return _page.Scroll.ViewportY;
        }
    }

    /// <inheritdoc/>
    public long Version => _version + (_page.HasPendingChanges ? 1 : 0);

    // Commits the document's pending edits and lays them out, counting the change.
    private void Sync()
    {
        if (_page.HasPendingChanges)
        {
            _version++;
            _page.Flush();
        }
    }

    /// <inheritdoc/>
    public void UpdateStyleAndLayout() => Sync();

    private LayoutQueries Q
    {
        get
        {
            Sync();
            return _page.Layout;
        }
    }

    private static LayoutRect Convert(OrRect r) => new(r.X, r.Y, r.Width, r.Height);

    /// <inheritdoc/>
    public void GetClientRects(MutableNode element, List<LayoutRect> into)
    {
        into.Clear();
        var buffer = new OrRect[16];
        int n;
        while ((n = Q.GetClientRects(element, buffer)) == buffer.Length)
        {
            buffer = new OrRect[buffer.Length * 4];
        }
        for (int i = 0; i < n; i++)
        {
            into.Add(Convert(buffer[i]));
        }
    }

    /// <inheritdoc/>
    public LayoutRect GetBoundingClientRect(MutableNode element) => Convert(Q.GetBoundingClientRect(element));

    /// <inheritdoc/>
    public bool HasBox(MutableNode element)
    {
        GetClientRects(element, _scratch);
        return _scratch.Count > 0;
    }

    /// <inheritdoc/>
    public MutableNode OffsetParent(MutableNode element) => Q.OffsetParent(element);

    /// <inheritdoc/>
    public int OffsetLeft(MutableNode element) => Q.OffsetLeft(element);

    /// <inheritdoc/>
    public int OffsetTop(MutableNode element) => Q.OffsetTop(element);

    /// <inheritdoc/>
    public int OffsetWidth(MutableNode element) => Q.OffsetWidth(element);

    /// <inheritdoc/>
    public int OffsetHeight(MutableNode element) => Q.OffsetHeight(element);

    /// <inheritdoc/>
    public int ClientLeft(MutableNode element) => Q.ClientLeft(element);

    /// <inheritdoc/>
    public int ClientTop(MutableNode element) => Q.ClientTop(element);

    /// <inheritdoc/>
    public int ClientWidth(MutableNode element) => Q.ClientWidth(element);

    /// <inheritdoc/>
    public int ClientHeight(MutableNode element) => Q.ClientHeight(element);

    /// <inheritdoc/>
    public int ScrollWidth(MutableNode element) => Q.ScrollWidth(element);

    /// <inheritdoc/>
    public int ScrollHeight(MutableNode element) => Q.ScrollHeight(element);

    private bool IsRoot(MutableNode element) => element == _page.MutableDocument!.DocumentElement;

    /// <inheritdoc/>
    public double ScrollLeft(MutableNode element) => IsRoot(element) ? ViewportScrollX : Q.ScrollLeft(element);

    /// <inheritdoc/>
    public double ScrollTop(MutableNode element) => IsRoot(element) ? ViewportScrollY : Q.ScrollTop(element);

    /// <inheritdoc/>
    public bool ScrollTo(MutableNode element, double left, double top)
    {
        Sync();
        Node node = _page.NodeOf(element);
        if (node.IsNull)
        {
            return false;
        }
        bool moved = _page.ScrollElementTo(node, Snap(left), Snap(top));
        if (moved)
        {
            _version++;
        }
        return moved;
    }

    /// <inheritdoc/>
    public bool ScrollViewportTo(double left, double top)
    {
        Sync();
        bool moved = _page.ScrollViewportTo(Snap(left), Snap(top));
        if (moved)
        {
            _version++;
        }
        return moved;
    }

    // A scroll offset is a whole number of device pixels, rounded half away from zero (observed in Chrome: scrollTop = 10.5 reads 11 at a
    // ratio of 1, and 10.5 at a ratio of 2).
    private double Snap(double offset) => Math.Round(offset * _page.DevicePixelRatio, MidpointRounding.AwayFromZero) / _page.DevicePixelRatio;

    // ---- scroll into view ----

    private bool ClipsOverflow(MutableNode element, out bool clipX, out bool clipY)
    {
        clipX = clipY = false;
        StyledNode s = StyledOf(element);
        if (s.IsNull || s.Kind != StyledNodeKind.Element)
        {
            return false;
        }
        ref readonly ComputedValues v = ref s.Values;
        clipX = v.OverflowX != OverflowKind.Visible;
        clipY = v.OverflowY != OverflowKind.Visible;
        return clipX || clipY;
    }

    private StyledNode StyledOf(MutableNode element)
    {
        Sync();
        Node node = _page.NodeOf(element);
        return node.IsNull ? default : _page.Page.Styled.FindBySource(node.Index);
    }

    private bool FirstFragment(MutableNode element, out Fragment fragment, out Box box)
    {
        fragment = default;
        box = default;
        StyledNode s = StyledOf(element);
        if (s.IsNull)
        {
            return false;
        }
        box = _page.Page.Boxes.PrincipalBox(s);
        if (box.IsNull)
        {
            return false;
        }
        fragment = _page.Page.Fragments.FragmentOf(box);
        return !fragment.IsNull;
    }

    // The scrolling box's visible area in viewport coordinates: its padding box less scroll bars (client size from the border edge).
    private bool TryScrollport(MutableNode element, out LayoutRect port)
    {
        port = default;
        if (!FirstFragment(element, out Fragment f, out _))
        {
            return false;
        }
        LayoutRect bcr = GetBoundingClientRect(element);
        port = new LayoutRect(bcr.X + f.Border.Left, bcr.Y + f.Border.Top, ClientWidth(element), ClientHeight(element));
        return true;
    }

    // CSSOM View "scroll an element into view" §6.3: the distance to scroll along one axis for an alignment. Edges A and B are the
    // start and end of the element and of the scrolling box.
    private static double Delta(ScrollAlignment align, double start, double end, double portStart, double portEnd)
    {
        switch (align)
        {
            case ScrollAlignment.Start:
                return start - portStart;
            case ScrollAlignment.End:
                return end - portEnd;
            case ScrollAlignment.Center:
                return ((start + end) / 2) - ((portStart + portEnd) / 2);
            default:
                bool aOutside = start < portStart;
                bool bOutside = end > portEnd;
                if (aOutside == bOutside)
                {
                    return 0;
                }
                bool smaller = end - start < portEnd - portStart;
                return aOutside ? (smaller ? start - portStart : end - portEnd) : (smaller ? end - portEnd : start - portStart);
        }
    }

    /// <inheritdoc/>
    public bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline)
    {
        if (!HasBox(element))
        {
            return false;
        }
        bool any = false;
        for (MutableNode a = Parent(element); !a.IsNull; a = Parent(a))
        {
            if (a.Kind != NodeKind.Element || IsRoot(a) || !ClipsOverflow(a, out bool cx, out bool cy) || !TryScrollport(a, out LayoutRect port))
            {
                continue;
            }
            LayoutRect box = GetBoundingClientRect(element);
            double dx = cx ? Delta(inline, box.X, box.Right, port.X, port.Right) : 0;
            double dy = cy ? Delta(block, box.Y, box.Bottom, port.Y, port.Bottom) : 0;
            if (dx != 0 || dy != 0)
            {
                any |= ScrollTo(a, ScrollLeft(a) + dx, ScrollTop(a) + dy);
            }
        }
        LayoutRect final = GetBoundingClientRect(element);
        double vx = Delta(inline, final.X, final.Right, 0, ViewportWidth);
        double vy = Delta(block, final.Y, final.Bottom, 0, ViewportHeight);
        if (vx != 0 || vy != 0)
        {
            any |= ScrollViewportTo(ViewportScrollX + vx, ViewportScrollY + vy);
        }
        return any;
    }

    private static MutableNode Parent(MutableNode n)
    {
        MutableNode p = n.Parent;
        return p.IsNull && n.IsShadowRoot ? n.Host : p;
    }

    // ---- boxes for the observers ----

    /// <inheritdoc/>
    public bool TryGetBoxMetrics(MutableNode element, out BoxMetrics metrics)
    {
        metrics = default;
        if (!FirstFragment(element, out Fragment f, out Box box) || box.Kind is BoxKind.Inline or BoxKind.Text or BoxKind.LineBreak)
        {
            return false;
        }
        Insets border = f.Border;
        Insets padding = f.Padding;
        double right = padding.Right;
        double bottom = padding.Bottom;
        // A classic scroll bar takes room from the padding box; the content box does not include it.
        double paddingBoxWidth = f.BorderBox.Width - border.Left - border.Right;
        double paddingBoxHeight = f.BorderBox.Height - border.Top - border.Bottom;
        double clientWidth = ClientWidth(element);
        double clientHeight = ClientHeight(element);
        if (!IsRoot(element))
        {
            if (paddingBoxWidth - clientWidth >= 1)
            {
                right += paddingBoxWidth - clientWidth;
            }
            if (paddingBoxHeight - clientHeight >= 1)
            {
                bottom += paddingBoxHeight - clientHeight;
            }
        }
        metrics = new BoxMetrics(f.BorderBox.Width, f.BorderBox.Height, border.Left, border.Top, border.Right, border.Bottom, padding.Left, padding.Top, right, bottom);
        return true;
    }

    /// <inheritdoc/>
    public bool TryGetClip(MutableNode element, out LayoutRect clip)
    {
        clip = default;
        if (!ClipsOverflow(element, out bool cx, out bool cy) || !FirstFragment(element, out Fragment f, out _))
        {
            return false;
        }
        LayoutRect bcr = GetBoundingClientRect(element);
        Insets b = f.Border;
        const double Far = 1e9;
        double x = cx ? bcr.X + b.Left : -Far;
        double y = cy ? bcr.Y + b.Top : -Far;
        double w = cx ? Math.Max(0, bcr.Width - b.Left - b.Right) : 2 * Far;
        double h = cy ? Math.Max(0, bcr.Height - b.Top - b.Bottom) : 2 * Far;
        clip = new LayoutRect(x, y, w, h);
        return true;
    }

    // ---- point queries ----

    /// <inheritdoc/>
    public MutableNode ElementFromPoint(double x, double y)
    {
        Sync();
        return _page.MutableElementFromPoint(x, y);
    }

    /// <inheritdoc/>
    public void ElementsFromPoint(double x, double y, List<MutableNode> into)
    {
        Sync();
        into.Clear();
        var buffer = new MutableNode[16];
        int n;
        while ((n = _page.MutableElementsFromPoint(x, y, buffer)) == buffer.Length)
        {
            buffer = new MutableNode[buffer.Length * 4];
        }
        for (int i = 0; i < n; i++)
        {
            into.Add(buffer[i]);
        }
    }

    /// <inheritdoc/>
    public bool CaretPositionFromPoint(double x, double y, out MutableNode node, out int offset)
    {
        Sync();
        return _page.MutableCaretPositionFromPoint(x, y, out node, out offset);
    }

    // ---- pointer capture and the window's place on the screen ----

    /// <inheritdoc/>
    public PointerCaptureOutcome SetPointerCapture(int pointerId, MutableNode element)
    {
        return Map(_page.SetPointerCapture(pointerId, _page.NodeOf(element)));
    }

    /// <inheritdoc/>
    public PointerCaptureOutcome ReleasePointerCapture(int pointerId, MutableNode element) => Map(_page.ReleasePointerCapture(pointerId, _page.NodeOf(element)));

    /// <inheritdoc/>
    public bool HasPointerCapture(int pointerId, MutableNode element) => _page.HasPointerCapture(pointerId, _page.NodeOf(element));

    /// <inheritdoc/>
    public double ScreenOffsetX
    {
        get => _page.ScreenOffsetX;
        set => _page.ScreenOffsetX = value;
    }

    /// <inheritdoc/>
    public double ScreenOffsetY
    {
        get => _page.ScreenOffsetY;
        set => _page.ScreenOffsetY = value;
    }

    private static PointerCaptureOutcome Map(PointerCaptureResult r) => r switch
    {
        PointerCaptureResult.Applied => PointerCaptureOutcome.Applied,
        PointerCaptureResult.NoEffect => PointerCaptureOutcome.NoEffect,
        PointerCaptureResult.InvalidPointerId => PointerCaptureOutcome.InvalidPointerId,
        _ => PointerCaptureOutcome.NotConnected,
    };

    // ---- focus and text editing: the page keeps the caret, selection and focus, so script goes through it ----

    /// <inheritdoc/>
    public void Focus(MutableNode element, bool preventScroll, bool? focusVisible)
    {
        Sync();
        _page.Focus(element, preventScroll, focusVisible);
        Touched();
    }

    /// <inheritdoc/>
    public void Blur()
    {
        Sync();
        _page.Blur();
        Touched();
    }

    /// <inheritdoc/>
    public string? GetTextValue(MutableNode control)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull || !_page.GetSelection(n, out _, out _) ? null : _page.GetValue(n);
    }

    /// <inheritdoc/>
    public void SetTextValue(MutableNode control, string value)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        if (!n.IsNull)
        {
            _page.SetValue(n, value);
        }
    }

    /// <inheritdoc/>
    public bool TryGetTextSelection(MutableNode control, out int start, out int end)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        start = end = 0;
        return !n.IsNull && _page.GetSelection(n, out start, out end);
    }

    /// <inheritdoc/>
    public void SetTextSelection(MutableNode control, int start, int end)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        if (!n.IsNull)
        {
            _page.SetSelection(n, start, end);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
