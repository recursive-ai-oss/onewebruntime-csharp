using System;
using System.Threading;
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
public sealed class OneRenderLayoutFactory : IFrameLayoutFactory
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

    // Set on the factory of a frame: its viewport follows the frame element.
    private Func<(double Width, double Height)>? FrameSize { get; init; }

    private Func<bool>? _scrollingDisabled;

    // The top page's canvases, for the frames' own.
    private CanvasBitmaps? FrameCanvases { get; init; }

    /// <inheritdoc/>
    public void FollowScrolling(Func<bool> disabled) => _scrollingDisabled = disabled;

    /// <inheritdoc/>
    /// <remarks>A frame's documents are laid out with this factory's fonts, sheets, images, <c>img</c> source choices and canvas bitmaps.</remarks>
    public ILayoutProviderFactory? ForFrame(MediaEnvironment media, Func<(double Width, double Height)> size) => new OneRenderLayoutFactory
    {
        DevicePixelRatio = DevicePixelRatio,
        ScreenOffsetX = ScreenOffsetX,
        ScreenOffsetY = ScreenOffsetY,
        StylesheetBytes = StylesheetBytes,
        Images = Images ?? Canvases?.Images,
        ImageDecoder = ImageDecoder,
        Fonts = Fonts,
        Scrollbars = Scrollbars,
        Media = media,
        FrameSize = size,
        FrameCanvases = Canvases ?? FrameCanvases,
    };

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
        // One image source chain: element choices first, then the canvases' source (which falls through to the store). A frame has a view
        // of the top page's canvases.
        OneRender.Image.ImageStore? store = Canvases?.Images ?? Images;
        CanvasBitmaps.FrameView? canvasView = FrameSize is not null && FrameCanvases is { } shared ? new CanvasBitmaps.FrameView(shared) : null;
        OneRender.Painting.IImageSource? source = (OneRender.Painting.IImageSource?)canvasView ?? Canvases ?? (OneRender.Painting.IImageSource?)Images;
        ElementImageSource? elementImages = store is not null && ImageDecoder is { } decoder
            ? new ElementImageSource(source!, store, decoder, document)
            : null;
        var images = (OneRender.Painting.IImageSource?)elementImages ?? source;
        var replaced = (OneRender.Tree.IResourceResolver?)elementImages ?? Canvases?.Images ?? Images;
        double viewportWidth = ViewportWidth, viewportHeight = ViewportHeight;
        if (FrameSize is { } frameSize)
        {
            // A frame's document starts at its element's size, so it sees no resize until the element changes.
            (viewportWidth, viewportHeight) = frameSize();
            viewportWidth = Math.Clamp(viewportWidth, 1, InteractivePage.MaxViewportSize);
            viewportHeight = Math.Clamp(viewportHeight, 1, InteractivePage.MaxViewportSize);
        }
        // The engine sets the document it makes this layout for; its policies hold for what the layout reads.
        Hosting.ScriptingContext? owner = Hosting.ScriptingContext.Current;
        Uri? frameBase = FrameSize is not null && documentUrl.IsAbsoluteUri && documentUrl.Scheme != "about" ? documentUrl : null;
        if (images is not null && replaced is not null && (owner is not null || frameBase is not null))
        {
            var own = new DocumentImageSource(images, replaced, frameBase, owner);
            (images, replaced) = (own, own);
        }
        Func<string, byte[]?>? sheets = StylesheetBytes;
        if (sheets is not null && owner is not null)
        {
            Func<string, byte[]?> read = sheets;
            sheets = address =>
            {
                using (owner.MakeCurrent())
                {
                    return read(address);
                }
            };
        }
        var frames = new OneRenderLayoutProvider.FrameHost(fonts);
        var options = new HtmlPageOptions(fonts)
        {
            FrameHost = frames,
            // The document runs scripts, so noscript is not drawn (HTML §15.3.1).
            HostRunsScripts = owner?.Host.Settings.ScriptingEnabled ?? true,
            PrintMedia = Media?.Features.Type == RecursiveAI.OneHtml.Css.MediaType.Print,
            ViewportWidth = viewportWidth,
            ViewportHeight = viewportHeight,
            DevicePixelRatio = DevicePixelRatio,
            BaseUrl = documentUrl.IsAbsoluteUri && documentUrl.Scheme != "about" ? documentUrl.AbsoluteUri : null,
            StylesheetBytes = sheets,
            Scrollbars = _scrollingDisabled?.Invoke() == true ? ScrollbarMode.Hidden : Scrollbars,
            Images = images,
            Replaced = replaced,
            // The pointer, hover and preference features of the host's media environment decide the cascade as they decide matchMedia.
            Media = Media?.Features is { } features ? features with { Width = viewportWidth, Height = viewportHeight, DevicePixelRatio = DevicePixelRatio } : null,
        };
        InteractivePage page = InteractivePage.Create(document, options);
        Canvases?.Attach(page);
        canvasView?.Attach(page);
        var provider = new OneRenderLayoutProvider(page, Media, fonts) { Printing = options.PrintMedia };
        frames.Provider = provider;
        provider.Bitmaps = Canvases ?? FrameCanvases;
        if (canvasView is not null)
        {
            canvasView.Changed = provider.Touched;
        }
        if (ImageDecoder is { } choices)
        {
            choices.ChoicesChanged += provider.ImagesChanged;
        }

        if (Media is { } environment)
        {
            environment.Changed += provider.MediaChanged;
        }

        provider.Unwire = () =>
        {
            if (Media is { } watched)
            {
                watched.Changed -= provider.MediaChanged;
            }

            if (ImageDecoder is { } wired)
            {
                wired.ChoicesChanged -= provider.ImagesChanged;
            }

            (Canvases ?? FrameCanvases)?.Detach(document);
        };
        provider.ScreenOffsetX = ScreenOffsetX;
        provider.ScreenOffsetY = ScreenOffsetY;
        provider.FrameSize = FrameSize;
        Current = provider;
        Created?.Invoke(provider);
        return provider;
    }
}

/// <summary>
/// The layout of one document on OneRender's <see cref="InteractivePage"/>. Every query commits the document's pending edits and
/// brings the page up to date first (CSSOM View §6 "update style and layout"); the page itself stays available for painting and input.
/// </summary>
public sealed partial class OneRenderLayoutProvider : ILayoutProvider, IInputLayout, Host.IPrintLayout, Host.ITimeOriginSink, Host.IDiscardableLayout, Host.IStyleLayout
{
    // Set by the factory: undoes what it wired from longer-lived objects to this layout.
    internal Action? Unwire { get; set; }

    private bool? _printing;

    // A page the host made itself stays as it was made.
    bool Host.IPrintLayout.Printing => _printing ?? _media?.Features.Type == RecursiveAI.OneHtml.Css.MediaType.Print;

    void Host.IPrintLayout.Resized(double width, double height, double devicePixelRatio)
    {
        Resize(width, height);
        SetDevicePixelRatio(devicePixelRatio);
    }

    internal bool Printing
    {
        init => _printing = value;
    }

    void Host.IDiscardableLayout.Discard()
    {
        Unwire?.Invoke();
        Unwire = null;
    }

    private IReadOnlyList<OneHtml.Css.RegisteredProperty>? _registrations;

    void Host.IStyleLayout.SetRegisteredProperties(IReadOnlyList<OneHtml.Css.RegisteredProperty> properties)
    {
        _registrations = properties;
        _version++;
        Changed?.Invoke();
    }

    private void ApplyRegistrations()
    {
        if (_registrations is { } properties)
        {
            _registrations = null;
            _page.SetRegisteredProperties(properties);
        }
    }

    bool Host.IStyleLayout.TryGetStyles(MutableNode element, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out OneHtml.Css.DocumentStyles? styles, out OneHtml.Node node)
    {
        OneHtml.Css.DocumentStyles current = FlushStyles();
        MutableDocument document = _page.MutableDocument!;
        // A read from a listener that runs while the page updates gets the page as it was: not the document as it is.
        if (!document.HasPendingChanges && document.Snapshot() is var snapshot && ReferenceEquals(current.Document, snapshot.Document) && snapshot.Contains(element))
        {
            styles = current;
            node = snapshot.ToNode(element);
            return true;
        }

        styles = null;
        node = default;
        return false;
    }

    /// <summary>
    /// Brings the styles of the document up to date (its pending edits, the state of its form controls, registered properties and the
    /// size of its frame) and returns them, without layout where the page does not need it: the styles <c>getComputedStyle</c> reads.
    /// </summary>
    /// <remarks>
    /// The styles are of the document's current snapshot, so <c>Page.MutableDocument.Snapshot().ToNode</c> gives the node to ask about;
    /// they hold until the next change and hold no animated values. Call on the event-loop thread.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the work.</param>
    public OneHtml.Css.DocumentStyles FlushStyles(CancellationToken cancellationToken = default)
    {
        ApplyFrameSize();
        MutableDocument document = _page.MutableDocument!;
        if (document.HasPendingChanges)
        {
            // Form state is read from a committed tree.
            document.Commit();
        }

        ApplyRegistrations();
        SyncFormState();
        bool pending = _page.HasPendingChanges;
        OneHtml.Css.DocumentStyles styles = _page.FlushStyles(cancellationToken);
        if (pending && !_page.HasPendingChanges)
        {
            // Container queries and the like: the page had to lay out.
            _version++;
            NotifyEmbedder();
        }

        return styles;
    }

    // Set once anything has animated: a filled animation keeps its values after it stops running.
    private bool _animated;

    bool Host.IStyleLayout.MayAnimate => _animated |= _page.IsAnimating;

    // The elements with hover and focus at the last rendering update. FlushStyles can lag behind a change of them (a focus or
    // mouseover listener reads before the page has restyled), so until the next update the renderer is asked.
    private (MutableNode Hovered, MutableNode Focused) _states;

    private (MutableNode, MutableNode) States() => (
        _page.HoveredElement.IsNull ? default : _page.EventNodeOf(_page.HoveredElement),
        _page.FocusedElement.IsNull ? default : _page.EventNodeOf(_page.FocusedElement));

    bool Host.IStyleLayout.StatesMoved => _states != States();

    // The host clock's reading at the document's time origin; input times are given to the page relative to it (see PageInput).
    internal double TimeOrigin { get; private set; }

    double Host.ITimeOriginSink.TimeOriginMonotonic
    {
        set => TimeOrigin = value;
    }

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
        // The document runs popovertarget and commandfor itself, so that its own events and reactions come with them; the page must not do it too.
        _page.HostRunsInvokers = true;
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
        NotifyEmbedder();
    }

    // The host changed what media queries see; a change of the viewport values alone is one the page made itself.
    internal void MediaChanged()
    {
        _page.SetMedia(_media!.Features);
        _version++;
        Changed?.Invoke();
        NotifyEmbedder();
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
        NotifyEmbedder();
    }

    // Commits the document's pending edits and lays them out, counting the change.
    internal Func<(double Width, double Height)>? FrameSize { get; set; }

    private void ApplyFrameSize()
    {
        if (FrameSize is { } size)
        {
            (double width, double height) = size();
            width = Math.Clamp(width, 1, InteractivePage.MaxViewportSize);
            height = Math.Clamp(height, 1, InteractivePage.MaxViewportSize);
            if (width != _page.ViewportWidth || height != _page.ViewportHeight)
            {
                _page.Resize(width, height);
                Touched();
            }
        }
    }

    private void Sync()
    {
        ApplyFrameSize();
        ApplyRegistrations();
        if (_imagesChanged)
        {
            _imagesChanged = false;
            _page.Flush();
            _page.ImageAvailable();
            _version++;
            NotifyEmbedder();
        }

        if (_page.HasPendingChanges)
        {
            _version++;
            _page.Flush();
            NotifyEmbedder();
        }
        else if ((_page.Flush() & InputOutcome.Relaid) != 0)
        {
            // Host-fed state (a popover opening, a dialog becoming modal) restyled the page without an edit to the tree.
            _version++;
            NotifyEmbedder();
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
        UpdateFrames();
        _states = States();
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
    public bool TryGetRangeClientRects(MutableNode startNode, int startOffset, MutableNode endNode, int endOffset, List<LayoutRect> into)
    {
        into.Clear();
        LayoutQueries queries = Q;
        var buffer = new OrRect[16];
        int n;
        while ((n = queries.GetRangeClientRects(startNode, startOffset, endNode, endOffset, buffer)) == buffer.Length)
        {
            buffer = new OrRect[buffer.Length * 4];
        }
        for (int i = 0; i < n; i++)
        {
            into.Add(Convert(buffer[i]));
        }
        return true;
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
        if (moved)
        {
            NotifyEmbedder();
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
        if (moved)
        {
            NotifyEmbedder();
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
    public bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline) =>
        ScrollIntoView(element, new ScrollIntoViewOptions { Behavior = ScrollBehavior.Instant, Block = Map(block), Inline = Map(inline) });

    /// <inheritdoc/>
    public bool ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment) =>
        ScrollIntoView(element, new ScrollIntoViewOptions { Behavior = ScrollBehavior.Instant, Block = Map(alignment), Inline = Map(alignment), OnlyIfNeeded = true });

    private bool ScrollIntoView(MutableNode element, in ScrollIntoViewOptions options)
    {
        Sync();
        bool moved = _page.ScrollIntoView(element, in options);
        if (moved)
        {
            _version++;
        }
        if (moved)
        {
            NotifyEmbedder();
        }

        return moved;
    }

    /// <inheritdoc/>
    public int DispatchPendingScrollEvents() => _page.DispatchPendingScrollEvents();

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
    public MutableNode ElementFromPoint(double x, double y, MutableNode root)
    {
        Sync();
        // CSSOM View §6.1: the renderer retargets the hit against the root the query is made on.
        return _page.MutableElementFromPoint(x, y, root);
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
        if (!MayTakeFocus())
        {
            return;
        }

        bool had = !_page.FocusedElement.IsNull;
        _page.Focus(element, preventScroll, focusVisible);
        if (!_page.FocusedElement.IsNull)
        {
            TookFocus(had);
        }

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
        return n.IsNull || !_page.GetSelection(n, out _, out _) ? null : _page.GetCommittedValue(n);
    }

    /// <inheritdoc/>
    public string? GetValueWithPreedit(MutableNode control)
    {
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull || !_page.TryGetPreeditRange(n, out _, out _) ? null : _page.GetValue(n);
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
            _page.SetSelection(n, start, end, fireSelectEvent: false);
        }
    }

    /// <inheritdoc/>
    public bool ExecCommand(string commandId, string value)
    {
        Sync();
        bool ran = _page.ExecCommand(commandId, value, out _);
        Touched();
        return ran;
    }

    /// <inheritdoc/>
    public bool TryGetDocumentSelection(out MutableNode anchorNode, out int anchorOffset, out MutableNode focusNode, out int focusOffset)
    {
        // No Sync: this is read while the renderer is dispatching the input that moved the selection, and it holds the selection already.
        return _page.TryGetMutableSelection(out anchorNode, out anchorOffset, out focusNode, out focusOffset);
    }

    /// <inheritdoc/>
    public void SetDocumentSelection(MutableNode anchorNode, int anchorOffset, MutableNode focusNode, int focusOffset)
    {
        Sync();
        if (anchorNode.IsNull || focusNode.IsNull)
        {
            _ = _page.RemoveSelection();
        }
        else
        {
            _ = _page.SetBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
