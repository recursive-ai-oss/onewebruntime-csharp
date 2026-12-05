using System;
using System.Linq;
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

    /// <summary>
    /// The decoder the host gives <c>WebHost.ImageDecoder</c>, when it should also steer layout: an <c>img</c> is then sized and painted from the image its
    /// <c>srcset</c>/<c>&lt;picture&gt;</c> choice names, and the document is laid out again when an image arrives late. It must be made over <see cref="Images"/>.
    /// Default: layout reads each <c>img</c>'s <c>src</c> attribute.
    /// </summary>
    public OneRenderImageDecoder? ImageDecoder { get; init; }

    /// <summary>
    /// The images of the page including the bitmaps of its canvases; it replaces <see cref="Images"/> (set neither, or the same store) and the page asks it for
    /// every <c>canvas</c> it lays out. Paint with the same instance as the rasterizer's image resolver. Ignored for <see cref="ExistingPage"/>: a page the host
    /// made has the host's own image source. Default: canvases show nothing.
    /// </summary>
    public CanvasBitmaps? Canvases { get; init; }

    /// <summary>The fonts text is measured and drawn with. Default: the faces packaged with OneRender.</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>The scroll bars the layout reserves room for. Default classic bars.</summary>
    public ScrollbarMode Scrollbars { get; init; } = ScrollbarMode.Classic;

    /// <summary>The host's media environment to keep in step with the viewport; null leaves it alone.</summary>
    public MediaEnvironment? Media { get; init; }

    /// <summary>
    /// A page the host already made over the document, to lay the document out with instead of making one: the host keeps owning it (its
    /// size, scale, painting and input) and the provider follows it. The page must follow the same <c>MutableDocument</c> the provider is
    /// made for (<see cref="InteractivePage.MutableDocument"/>). Default: the factory makes the page.
    /// </summary>
    public InteractivePage? ExistingPage { get; set; }

    /// <summary>
    /// True when the host makes its page after the document is already in use: a layout provider is then only made once <see cref="ExistingPage"/> is set,
    /// and asking for one earlier throws <see cref="InvalidOperationException"/> instead of making a page of the factory's own. Default false.
    /// </summary>
    public bool AwaitExistingPage { get; init; }

    /// <summary>The provider made last, so a host can paint it and feed it input through <see cref="OneRenderLayoutProvider.Page"/>.</summary>
    public OneRenderLayoutProvider? Current { get; private set; }

    /// <summary>Raised when a provider is made.</summary>
    public event Action<OneRenderLayoutProvider>? Created;

    /// <inheritdoc/>
    public ILayoutProvider Create(MutableDocument document, Uri documentUrl)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(documentUrl);
        IFontProvider fonts = Fonts ?? FontProviders.CreateDefault();
        if (AwaitExistingPage && ExistingPage is null)
        {
            throw new InvalidOperationException("The host has not made the page for this document yet, so layout is not available.");
        }
        if (ExistingPage is { } existing)
        {
            if (!ReferenceEquals(existing.MutableDocument, document))
            {
                throw new ArgumentException("The existing page does not follow this document: make it with InteractivePage.Create(MutableDocument, ...) over the document the web page is attached to.", nameof(document));
            }
            var adopted = new OneRenderLayoutProvider(existing, Media, fonts);
            Current = adopted;
            Created?.Invoke(adopted);
            return adopted;
        }
        // One image source chain: element choices first, then the canvases' source (which falls through to the store).
        OneRender.Image.ImageStore? store = Canvases?.Images ?? Images;
        ElementImageSource? elementImages = store is not null && ImageDecoder is { } decoder
            ? new ElementImageSource((OneRender.Painting.IImageSource?)Canvases ?? store, store, decoder, document)
            : null;
        var options = new HtmlPageOptions(fonts)
        {
            ViewportWidth = ViewportWidth,
            ViewportHeight = ViewportHeight,
            DevicePixelRatio = DevicePixelRatio,
            BaseUrl = documentUrl.IsAbsoluteUri && documentUrl.Scheme != "about" ? documentUrl.AbsoluteUri : null,
            StylesheetBytes = StylesheetBytes,
            Scrollbars = Scrollbars,
            Images = (OneRender.Painting.IImageSource?)elementImages ?? Canvases ?? (OneRender.Painting.IImageSource?)Images,
            Replaced = (OneRender.Tree.IResourceResolver?)elementImages ?? Canvases?.Images ?? Images,
        };
        InteractivePage page = InteractivePage.Create(document, options);
        Canvases?.Attach(page);
        var provider = new OneRenderLayoutProvider(page, Media, fonts);
        if (ImageDecoder is { } choices)
        {
            choices.ChoicesChanged += provider.ImagesChanged;
        }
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
public sealed partial class OneRenderLayoutProvider : ILayoutProvider, IInputLayout
{
    private readonly InteractivePage _page;
    private readonly MediaEnvironment? _media;
    private readonly List<LayoutRect> _scratch = [];
    private long _version;

    private readonly IFontProvider _fonts;

    /// <summary>The fonts this document is laid out with, <c>@font-face</c> faces included.</summary>
    public IFontProvider Fonts => _fonts;

    internal OneRenderLayoutProvider(InteractivePage page, MediaEnvironment? media, IFontProvider fonts)
    {
        _page = page;
        _fonts = fonts;
        _page.FontFacesChanged += (_, _) => FontFacesChangedCore?.Invoke();
        _media = media;
        // Scrolling queues its scroll and scrollend events; the document fires them in the rendering update's scroll steps (CSSOM View §13).
        _page.DeferScrollEvents = true;
        _page.ViewportChanged += OnViewportChanged;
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

    // The page raises this after layout follows a new viewport size or device pixel ratio: matchMedia lists see the new values and the
    // document asks for a rendering update, which fires resize and runs the observers.
    private void OnViewportChanged(InteractivePage page, in ViewportInfo previous, in ViewportInfo current) => Touched();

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

    private bool _imagesChanged;

    // An element's chosen image changed or arrived: the next query (or rendering update) lays the document out again with it.
    internal void ImagesChanged()
    {
        _imagesChanged = true;
        Changed?.Invoke();
    }

    // Commits the document's pending edits and lays them out, counting the change.
    private void Sync()
    {
        if (_imagesChanged)
        {
            _imagesChanged = false;
            _page.Flush();
            _page.ImageAvailable();
            _version++;
        }

        if (_page.HasPendingChanges)
        {
            _version++;
            _page.Flush();
        }
        else if ((_page.Flush() & InputOutcome.Relaid) != 0)
        {
            // Host-fed state (a popover opening, a dialog becoming modal) restyled the page without an edit to the tree.
            _version++;
        }
        ApplyRangeValues();
    }

    // A range's value that script set before the renderer had the element (a component sets it while it renders) waits here until it has.
    private readonly Dictionary<MutableNode, string> _rangeValues = [];

    private void ApplyRangeValues()
    {
        if (_rangeValues.Count == 0)
        {
            return;
        }
        foreach (KeyValuePair<MutableNode, string> pair in _rangeValues.ToArray())
        {
            Node n = _page.NodeOfEventNode(pair.Key);
            if (n.IsNull)
            {
                continue;
            }
            _rangeValues.Remove(pair.Key);
            if (double.TryParse(pair.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            {
                _page.SetRangeValue(n, v);
            }
        }
    }

    /// <inheritdoc/>
    public void UpdateStyleAndLayout()
    {
        Sync();
        SyncFormState();
    }

    private readonly List<OneHtml.Selectors.FormStateChange> _formChanges = [];

    // HTML §4.10.5.4 and §4.10.7: a checkbox's checkedness and a select's selectedness that script set are part of how the control is drawn,
    // but they live in the document's form state, not in its attributes, so the page does not see them as edits. Once per rendering update the
    // changes since the last one are handed to the page, which restyles and repaints what they reach.
    private void SyncFormState()
    {
        MutableDocument document = _page.MutableDocument!;
        ApplySelectedIndexes();
        OneHtml.Mutation.WorkingSnapshot snapshot;
        try
        {
            snapshot = document.Snapshot();
        }
        catch (InvalidOperationException)
        {
            // Edits are still pending: the next update takes the changes.
            return;
        }
        _formChanges.Clear();
        if (document.TakeFormStateChanges(snapshot, _formChanges) == 0)
        {
            return;
        }
        foreach (OneHtml.Selectors.FormStateChange change in _formChanges)
        {
            if (change.Kind != OneHtml.Selectors.FormStateKind.Checked)
            {
                continue;
            }
            MutableNode node = snapshot.ToMutable(change.Element);
            string tag = node.TagName;
            if (string.Equals(tag, "input", StringComparison.OrdinalIgnoreCase))
            {
                _page.SetChecked(_page.NodeOf(node), node.Checked);
            }
        }
        ApplySelectedIndexes();
    }

    private readonly Dictionary<MutableNode, int> _selectedIndexes = [];

    /// <inheritdoc/>
    public void SetSelectedIndex(MutableNode select, int selectedIndex) => _selectedIndexes[select] = selectedIndex;

    private readonly Dictionary<MutableNode, bool> _optionSelectedness = [];

    /// <inheritdoc/>
    public void SetOptionSelected(MutableNode option, bool selected) => _optionSelectedness[option] = selected;

    private void ApplySelectedIndexes()
    {
        if (_optionSelectedness.Count > 0)
        {
            foreach (KeyValuePair<MutableNode, bool> pair in _optionSelectedness)
            {
                _page.SetOptionSelected(_page.NodeOf(pair.Key), pair.Value);
            }

            _optionSelectedness.Clear();
        }

        if (_selectedIndexes.Count == 0)
        {
            return;
        }
        foreach (KeyValuePair<MutableNode, int> pair in _selectedIndexes)
        {
            _page.SetSelectedIndex(_page.NodeOf(pair.Key), pair.Value);
        }
        _selectedIndexes.Clear();
    }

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
    // Workaround: onerender: a text-range rectangle query on LayoutQueries would own this; it is built here from the public fragment tree (the line fragments
    // of the text's box, found under its parent's fragments, and the x of each glyph cluster).
    public void GetTextRects(MutableNode text, int start, int end, List<LayoutRect> into)
    {
        into.Clear();
        LayoutQueries queries = Q;
        Node node = _page.NodeOf(text);
        if (node.IsNull)
        {
            return;
        }
        HtmlPage page = _page.Page;
        StyledNode styled = page.Styled.FindBySource(node.Index);
        StyledNode parent = styled.IsNull ? default : styled.Parent;
        if (parent.IsNull)
        {
            return;
        }
        FragmentTree tree = page.Fragments;
        Box textBox = page.Boxes.PrincipalBox(styled);
        Fragment first = tree.FragmentOf(page.Boxes.PrincipalBox(parent));
        if (textBox.IsNull || first.IsNull)
        {
            return;
        }
        // Viewport position of the parent's first fragment against its document position: the same shift applies to the text inside it.
        var firstRect = new OrRect[1];
        if (queries.GetClientRects(parent, firstRect) == 0)
        {
            return;
        }
        OrRect firstAbsolute = tree.AbsoluteBorderBox(first);
        double dx = firstRect[0].X - firstAbsolute.X, dy = firstRect[0].Y - firstAbsolute.Y;

        // The text the layout shows has collapsed white space; its offsets are the node data's offsets with the dropped characters taken out.
        string data = text.Data ?? string.Empty;
        ReadOnlySpan<char> shown = styled.Text;
        int from = ShownOffset(data, shown, Math.Clamp(start, 0, data.Length));
        int to = start == end ? from : ShownOffset(data, shown, Math.Clamp(end, 0, data.Length));
        bool position = start == end;
        for (Fragment piece = first; !piece.IsNull; piece = piece.NextOfBox)
        {
            foreach (Fragment f in Descendants(piece))
            {
                if (f.Kind != FragmentKind.Text || !f.Box.Equals(textBox))
                {
                    continue;
                }
                int fragmentStart = f.TextStart, fragmentEnd = fragmentStart + f.TextLength;
                int a = Math.Max(from, fragmentStart), b = Math.Min(to, fragmentEnd);
                if (position ? a > fragmentEnd || a < fragmentStart || into.Count > 0 : a >= b)
                {
                    continue;
                }
                double x0 = GlyphX(tree, f, position ? from : a), x1 = position ? x0 : GlyphX(tree, f, b);
                OrRect r = tree.AbsoluteBorderBox(f);
                into.Add(new LayoutRect(r.X + dx + Math.Min(x0, x1), r.Y + dy, Math.Abs(x1 - x0), r.Height));
            }
        }
    }

    // The fragments below one fragment, in tree order.
    private static IEnumerable<Fragment> Descendants(Fragment root)
    {
        for (Fragment f = root.FirstChild; !f.IsNull;)
        {
            yield return f;
            if (!f.FirstChild.IsNull)
            {
                f = f.FirstChild;
                continue;
            }
            while (!f.IsNull && f.NextSibling.IsNull)
            {
                f = f.Parent;
                if (f.Equals(root))
                {
                    yield break;
                }
            }
            f = f.IsNull ? f : f.NextSibling;
        }
    }

    // The offset in the text the layout shows for an offset in the node's data: characters the layout dropped (collapsed white space) do not count.
    private static int ShownOffset(string data, ReadOnlySpan<char> shown, int offset)
    {
        if (data.Length == shown.Length)
        {
            return offset;
        }
        int p = 0;
        for (int d = 0; d < offset && p < shown.Length; d++)
        {
            if (data[d] == shown[p] || (char.IsWhiteSpace(data[d]) && char.IsWhiteSpace(shown[p])))
            {
                p++;
            }
        }
        return p;
    }

    // The x of the boundary before a text offset, from the left edge of the fragment (the cluster that starts at or before it).
    private static double GlyphX(FragmentTree tree, Fragment f, int offset)
    {
        double width = f.BorderBox.Width;
        GlyphRunId id = f.GlyphRun;
        if (!id.IsValid)
        {
            return 0;
        }
        GlyphRun run = tree.GetGlyphRun(id);
        ReadOnlySpan<double> xs = tree.GlyphX(in run);
        ReadOnlySpan<int> clusters = tree.GlyphClusters(in run);
        if (xs.Length == 0)
        {
            return 0;
        }
        int end = f.TextStart + f.TextLength;
        if (run.RightToLeft)
        {
            if (offset <= f.TextStart)
            {
                return width;
            }
            if (offset >= end)
            {
                return 0;
            }
            for (int k = 0; k < xs.Length; k++)
            {
                if (clusters[k] == offset)
                {
                    return k + 1 < xs.Length ? xs[k + 1] : width;
                }
            }
            return width;
        }
        if (offset >= end)
        {
            return width;
        }
        int best = -1;
        for (int k = 0; k < xs.Length; k++)
        {
            if (clusters[k] <= offset && (best < 0 || clusters[k] >= clusters[best]))
            {
                best = k;
            }
        }
        return best < 0 ? 0 : xs[best];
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

    private static ScrollToOptions Instant(double left, double top) => new() { Left = left, Top = top, Behavior = ScrollBehavior.Instant };

    /// <inheritdoc/>
    public bool ScrollTo(MutableNode element, double left, double top)
    {
        Sync();
        bool moved = IsRoot(element) ? _page.ScrollViewport(Instant(left, top)) : _page.ScrollTo(element, Instant(left, top));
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
        bool moved = _page.ScrollViewport(Instant(left, top));
        if (moved)
        {
            _version++;
        }
        return moved;
    }

    private static ScrollLogicalPosition Map(ScrollAlignment a) => a switch
    {
        ScrollAlignment.Start => ScrollLogicalPosition.Start,
        ScrollAlignment.Center => ScrollLogicalPosition.Center,
        ScrollAlignment.End => ScrollLogicalPosition.End,
        _ => ScrollLogicalPosition.Nearest,
    };

    /// <inheritdoc/>
    public bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline)
    {
        Sync();
        bool moved = _page.ScrollIntoView(element, new ScrollIntoViewOptions { Behavior = ScrollBehavior.Instant, Block = Map(block), Inline = Map(inline) });
        if (moved)
        {
            _version++;
        }
        return moved;
    }

    /// <inheritdoc/>
    public int DispatchPendingScrollEvents()
    {
        try
        {
            return _page.DispatchPendingScrollEvents();
        }
        catch (ArgumentException)
        {
            // Workaround: onerender: a scroll queued for an element is held as a node of the page's numbering at the time, and edits that rebuilt the page before the
            // rendering step make it a node of an older numbering ("The target belongs to another document"). The renderer drops the rest of the batch and the
            // exception would end the whole rendering update, including the animation frame callbacks an editor measures in. The events of that batch are lost.
            return 0;
        }
    }

    /// <inheritdoc/>
    public int PendingScrollEventCount => _page.PendingScrollEventCount;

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

    // ---- observers, visibility and resolved style ----

    /// <inheritdoc/>
    public bool TryGetResizeObservation(MutableNode element, out LayoutResizeObservation observation)
    {
        observation = default;
        if (!Q.GetResizeObservation(element, out ResizeObservation r))
        {
            return false;
        }
        observation = new LayoutResizeObservation(true, r.ContentBox.Width, r.ContentBox.Height, r.BorderBox.Width, r.BorderBox.Height, r.DevicePixelContentBox.Width, r.DevicePixelContentBox.Height, r.ContentLeft, r.ContentTop);
        return true;
    }

    private static MarginLength Length(LayoutMarginValue v) => new(v.Value, v.IsPercent);

    private static IntersectionMargin Convert(in LayoutMargins m) => new(Length(m.Top), Length(m.Right), Length(m.Bottom), Length(m.Left));

    /// <inheritdoc/>
    public bool ComputeIntersection(MutableNode target, MutableNode root, in LayoutMargins rootMargin, in LayoutMargins scrollMargin, out LayoutIntersection result)
    {
        Sync();
        bool hit = _page.Layout.ComputeIntersection(target, root, Convert(in rootMargin), Convert(in scrollMargin), out IntersectionResult r);
        result = new LayoutIntersection(Convert(r.TargetRect), Convert(r.RootBounds), Convert(r.IntersectionRect), r.IsIntersecting, r.IntersectionRatio, root.IsNull || HasBox(root));
        return hit;
    }

    /// <inheritdoc/>
    public bool CheckVisibility(MutableNode element, in LayoutVisibilityOptions options)
    {
        var o = new CheckVisibilityOptions { CheckOpacity = options.CheckOpacity, CheckVisibilityCss = options.CheckVisibilityCss, ContentVisibilityAuto = options.ContentVisibilityAuto };
        return Q.CheckVisibility(element, in o);
    }

    /// <inheritdoc/>
    public string? GetResolvedValue(MutableNode element, string? pseudoElement, string property)
    {
        PseudoElementTarget pseudo = PseudoElementTarget.None;
        if (!string.IsNullOrEmpty(pseudoElement))
        {
            switch (pseudoElement.TrimStart(':').ToLowerInvariant())
            {
                case "before":
                    pseudo = PseudoElementTarget.Before;
                    break;
                case "after":
                    pseudo = PseudoElementTarget.After;
                    break;
                default:
                    return null;
            }
        }
        return _page.GetResolvedValue(element, property, pseudo);
    }

    // ---- point queries ----

    /// <inheritdoc/>
    public MutableNode ElementFromPoint(double x, double y)
    {
        Sync();
        // Workaround: onerender. In 1.7.0-preview.8 InteractivePage.MutableElementFromPoint stops at a shadow host (it answers for the document).
        // The page's own elementFromPoint answers for the document, stopping at a shadow host; the platform retargets per root (CSSOM View §6.2),
        // so it needs the deepest topmost element as it is, which the page's list of hits starts with.
        var top = new MutableNode[1];
        return _page.MutableElementsFromPoint(x, y, top) > 0 ? top[0] : default;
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
    public bool IsComposing => _page.IsComposing;

    /// <inheritdoc/>
    public string? GetTextValue(MutableNode control)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull || !_page.GetSelection(n, out _, out _) ? null : _page.GetValue(n);
    }

    /// <inheritdoc/>
    public string? GetRangeValue(MutableNode control)
    {
        Sync();
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull ? null : _page.GetRangeValue(n).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <inheritdoc/>
    public void SetRangeValue(MutableNode control, string value)
    {
        _rangeValues[control] = value;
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
