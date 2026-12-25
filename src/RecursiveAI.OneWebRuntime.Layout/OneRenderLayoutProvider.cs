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
    /// <remarks>False for a frame's factory, whose viewport is known only from the layout around it, and when the host makes the page.</remarks>
    public bool TrySyncMedia(MutableDocument document)
    {
        if (Media is not { } media || FrameSize is not null || ExistingPage is not null || AwaitExistingPage)
        {
            return false;
        }
        media.Features = media.Features with { Width = ViewportWidth, Height = ViewportHeight, DevicePixelRatio = DevicePixelRatio };
        return true;
    }

    /// <inheritdoc/>
    public ILayoutProvider Create(MutableDocument document, Uri documentUrl)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(documentUrl);
        IFontProvider fonts = Fonts ?? PackagedFonts.CreateProvider();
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
            var adopted = new OneRenderLayoutProvider(existing, Media, fonts) { Stop = Hosting.ScriptingContext.Current?.LayoutStop ?? default };
            Current = adopted;
            Created?.Invoke(adopted);
            return adopted;
        }
        // One image source chain: element choices first, then the canvases' source (which falls through to the store). A frame has a view
        // of the top page's canvases.
        OneRender.Image.ImageStore? store = Canvases?.Images ?? Images;
        CanvasBitmaps.FrameView? canvasView = FrameSize is not null && FrameCanvases is { } shared ? new CanvasBitmaps.FrameView(shared) : null;
        OneRender.Painting.IImageSource? source = (OneRender.Painting.IImageSource?)canvasView ?? Canvases ?? (OneRender.Painting.IImageSource?)Images;
        var addresses = new AddressPool();
        ElementImageSource? elementImages = store is not null && ImageDecoder is { } decoder
            ? new ElementImageSource(source!, store, decoder, document, addresses)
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
            var own = new DocumentImageSource(images, replaced, frameBase, owner, addresses);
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
        var frames = new OneRenderLayoutProvider.FrameHost();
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
        CancellationToken stop = owner?.LayoutStop ?? default;
        InteractivePage page = InteractivePage.Create(document, options, cancellationToken: stop);
        if (elementImages is not null)
        {
            elementImages.PageNodes = node =>
            {
                try
                {
                    return page.MutableNodeOf(node);
                }
                catch (ArgumentException)
                {
                    return null; // a node of a version the page does not show yet
                }
            };
        }
        Canvases?.Attach(page, stop);
        canvasView?.Attach(page, stop);
        var provider = new OneRenderLayoutProvider(page, Media, fonts) { Printing = options.PrintMedia, Stop = stop };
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
public sealed partial class OneRenderLayoutProvider : ILayoutProvider, IInputLayout, Host.IPrintLayout, Host.IMediaControlsLayout, Host.ITimeOriginSink, Host.IDiscardableLayout, Host.IStyleLayout, Html.ILazyTextValues, Timing.ITextRectLayout
{
    // Cancelled when the document ends (ScriptingContext.LayoutStop). Every call into the renderer that can take long gets it. A layout
    // it stopped is left half-done, so from then on the page is not asked to lay out again and queries answer as without layout.
    internal CancellationToken Stop { get; init; }

    internal bool Stopped => Stop.IsCancellationRequested;

    // False once the document has ended. Pending edits are laid out here first: the renderer's own queries would lay them out
    // without the token.
    internal bool Ready() => !Stopped && (!_page.HasPendingChanges || Sync());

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
            _page.SetRegisteredProperties(properties, Stop);
        }
    }

    bool Host.IStyleLayout.TryGetStyles(MutableNode element, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out OneHtml.Css.DocumentStyles? styles, out OneHtml.Node node)
    {
        OneHtml.Css.DocumentStyles current;
        try
        {
            current = FlushStyles();
        }
        catch (OperationCanceledException) when (Stopped)
        {
            styles = null;
            node = default;
            return false;
        }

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
    /// <exception cref="OperationCanceledException">The token was cancelled, or the document has ended.</exception>
    public OneHtml.Css.DocumentStyles FlushStyles(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.CanBeCanceled && Stop.CanBeCanceled)
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Stop);
            return FlushStylesCore(either.Token);
        }

        return FlushStylesCore(cancellationToken.CanBeCanceled ? cancellationToken : Stop);
    }

    private OneHtml.Css.DocumentStyles FlushStylesCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ApplyFrameSize();
        ApplyRegistrations();
        ApplySelectedIndexes();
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

    // The elements script has animated: a filled animation keeps its values after it stops running, and no style says so.
    private readonly HashSet<ulong> _scriptAnimated = [];

    bool Host.IStyleLayout.HasScriptAnimation(MutableNode element) => _scriptAnimated.Count > 0 && _scriptAnimated.Contains(element.Key);

    int Host.IStyleLayout.ScriptAnimatedCount => _scriptAnimated.Count;

    // The host clock's reading at the document's time origin; input times are given to the page relative to it (see PageInput).
    internal double TimeOrigin { get; private set; }

    double Host.ITimeOriginSink.TimeOriginMonotonic
    {
        set => TimeOrigin = value;
    }

    private readonly InteractivePage _page;
    private readonly MediaEnvironment? _media;
    // Where the page writes rectangles: observers ask for every element after every change, so it is kept. It grows to the longest answer.
    private OrRect[] _rects = new OrRect[16];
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
        if (!Ready())
        {
            return;
        }

        try
        {
            _page.Resize(width, height, Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }

        Touched();
    }

    /// <summary>Changes the device pixel ratio.</summary>
    /// <param name="devicePixelRatio">Device pixels per CSS pixel, above 0.</param>
    public void SetDevicePixelRatio(double devicePixelRatio)
    {
        if (!Ready())
        {
            return;
        }

        try
        {
            _page.SetDevicePixelRatio(devicePixelRatio, Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }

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
        if (!Ready())
        {
            return;
        }

        try
        {
            _page.SetMedia(_media!.Features, cancellationToken: Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }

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
    public (double X, double Y) ScrollOffsetAsShown => (_page.Scroll.ViewportX, _page.Scroll.ViewportY);

    /// <inheritdoc/>
    public double ViewportScrollX
    {
        get
        {
            // Layout can only pull a scroll position back, so a page that has not scrolled needs none to answer.
            if (_page.Scroll.ViewportX != 0)
            {
                Sync();
            }
            return _page.Scroll.ViewportX;
        }
    }

    /// <inheritdoc/>
    public double ViewportScrollY
    {
        get
        {
            // Layout can only pull a scroll position back, so a page that has not scrolled needs none to answer.
            if (_page.Scroll.ViewportY != 0)
            {
                Sync();
            }
            return _page.Scroll.ViewportY;
        }
    }

    /// <inheritdoc/>
    public long Version => _version + _page.Generation + (_page.HasPendingChanges ? 1 : 0);

    long ILayoutProvider.LayoutOnlyVersion => Version - _compositedFrames;

    private long _compositedFrames;
    private long _animatedFrames;

    long ILayoutProvider.AnimatedFrames => _animatedFrames;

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
                _page.Resize(width, height, Stop);
                Touched();
            }
        }
    }

    // Brings the page up to date. False when the document has ended, before or during the work.
    private bool Sync()
    {
        if (Stopped)
        {
            return false;
        }

        try
        {
            Update();
            return true;
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return false;
        }
    }

    private void Update()
    {
        ApplyFrameSize();
        ApplyRegistrations();
        if (_imagesChanged)
        {
            _imagesChanged = false;
            _page.Flush(Stop);
            _page.ImageAvailable(Stop);
            _version++;
            NotifyEmbedder();
        }

        if (_page.HasPendingChanges)
        {
            _version++;
            _page.Flush(Stop);
            NotifyEmbedder();
        }
        else if ((_page.Flush(Stop) & InputOutcome.Relaid) != 0)
        {
            // Host-fed state (a popover opening, a dialog becoming modal) restyled the page without an edit to the tree.
            _version++;
            NotifyEmbedder();
        }
        _unshownValues.Clear();
        ApplyRangeValues();
    }

    // The controls whose value a script set since the page was last brought up to date.
    private readonly HashSet<MutableNode> _unshownValues = [];

    // The value reaches the page with the document's form state, which the page takes before anything it lays out or any input.
    void Html.ILazyTextValues.ValueSetByScript(MutableNode control, bool changed)
    {
        // A value that changed and is again the text the page shows (value = "", then the old value: the usual way to move the caret to
        // the end) looks to the page like no change at all, so the caret is moved here.
        Node n = changed && control.IsConnected ? _page.NodeOfEventNode(control) : default;
        if (!n.IsNull && _page.GetCommittedValue(n) is var shown && shown == control.Value)
        {
            _page.SetSelection(n, shown.Length, shown.Length, fireSelectEvent: false);
        }
        _unshownValues.Add(control);
        Touched();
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
            // A dropped control's slot may have been given back since.
            if (pair.Key.IsStale)
            {
                _rangeValues.Remove(pair.Key);
                continue;
            }
            Node n = _page.NodeOfEventNode(pair.Key);
            if (n.IsNull)
            {
                continue;
            }
            _rangeValues.Remove(pair.Key);
            if (double.TryParse(pair.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            {
                _page.SetRangeValue(n, v, Stop);
            }
        }
    }

    /// <inheritdoc/>
    public void UpdateStyleAndLayout()
    {
        if (!Sync())
        {
            return;
        }

        try
        {
            ApplySelectedIndexes();
            UpdateFrames();
        }
        catch (OperationCanceledException) when (Stopped)
        {
        }
    }

    private readonly Dictionary<MutableNode, int> _selectedIndexes = [];

    /// <inheritdoc/>
    public void SetSelectedIndex(MutableNode select, int selectedIndex) => _selectedIndexes[select] = selectedIndex;

    private readonly Dictionary<MutableNode, bool> _optionSelectedness = [];

    /// <inheritdoc/>
    public void SetOptionSelected(MutableNode option, bool selected) => _optionSelectedness[option] = selected;

    /// <inheritdoc/>
    public bool? IsOptionSelected(MutableNode option) => Ready() ? _page.IsOptionSelected(_page.NodeOf(option)) : null;

    // Selectedness that script set is part of how a select is drawn; the page is told it at each update. Checkedness and the rest of
    // the form state and top layer the page takes from the document itself.
    private void ApplySelectedIndexes()
    {
        if (_optionSelectedness.Count > 0)
        {
            foreach (KeyValuePair<MutableNode, bool> pair in _optionSelectedness)
            {
                if (!pair.Key.IsStale)
                {
                    _page.SetOptionSelected(_page.NodeOf(pair.Key), pair.Value, Stop);
                }
            }

            _optionSelectedness.Clear();
        }

        if (_selectedIndexes.Count == 0)
        {
            return;
        }
        foreach (KeyValuePair<MutableNode, int> pair in _selectedIndexes)
        {
            if (!pair.Key.IsStale)
            {
                _page.SetSelectedIndex(_page.NodeOf(pair.Key), pair.Value, Stop);
            }
        }
        _selectedIndexes.Clear();
    }

    // Null once the document has ended.
    private LayoutQueries? Q => Sync() ? _page.Layout : null;

    private static LayoutRect Convert(OrRect r) => new(r.X, r.Y, r.Width, r.Height);

    /// <inheritdoc/>
    public void GetClientRects(MutableNode element, List<LayoutRect> into)
    {
        into.Clear();
        if (Q is not { } queries)
        {
            return;
        }
        int n;
        while ((n = queries.GetClientRects(element, _rects)) == _rects.Length)
        {
            _rects = new OrRect[_rects.Length * 4];
        }
        for (int i = 0; i < n; i++)
        {
            into.Add(Convert(_rects[i]));
        }
    }

    /// <inheritdoc/>
    public bool TryGetRangeClientRects(MutableNode startNode, int startOffset, MutableNode endNode, int endOffset, List<LayoutRect> into)
    {
        into.Clear();
        if (Q is not { } queries)
        {
            return false;
        }
        int n;
        while ((n = queries.GetRangeClientRects(startNode, startOffset, endNode, endOffset, _rects)) == _rects.Length)
        {
            _rects = new OrRect[_rects.Length * 4];
        }
        for (int i = 0; i < n; i++)
        {
            into.Add(Convert(_rects[i]));
        }
        return true;
    }

    bool Timing.ITextRectLayout.TryGetTextRects(MutableNode text, List<LayoutRect> into)
    {
        into.Clear();
        if (Q is null)
        {
            return false;
        }

        // The page's own node gives its data as a span.
        Node node = _page.NodeOf(text);
        if (node.IsNull || node.Data.IsWhiteSpace())
        {
            return false;
        }

        return TryGetRangeClientRects(text, 0, text, node.Data.Length, into);
    }

    /// <inheritdoc/>
    public LayoutRect GetBoundingClientRect(MutableNode element) => Q is { } q ? Convert(q.GetBoundingClientRect(element)) : default;

    /// <inheritdoc/>
    public bool HasBox(MutableNode element) => Q is { } q && q.GetClientRects(element, _rects.AsSpan(0, 1)) > 0;

    /// <inheritdoc/>
    public MutableNode OffsetParent(MutableNode element) => Q is { } q ? q.OffsetParent(element) : default;

    /// <inheritdoc/>
    public int OffsetLeft(MutableNode element) => Q?.OffsetLeft(element) ?? 0;

    /// <inheritdoc/>
    public int OffsetTop(MutableNode element) => Q?.OffsetTop(element) ?? 0;

    /// <inheritdoc/>
    public int OffsetWidth(MutableNode element) => Q?.OffsetWidth(element) ?? 0;

    /// <inheritdoc/>
    public int OffsetHeight(MutableNode element) => Q?.OffsetHeight(element) ?? 0;

    /// <inheritdoc/>
    public int ClientLeft(MutableNode element) => Q?.ClientLeft(element) ?? 0;

    /// <inheritdoc/>
    public int ClientTop(MutableNode element) => Q?.ClientTop(element) ?? 0;

    /// <inheritdoc/>
    public int ClientWidth(MutableNode element) => Q?.ClientWidth(element) ?? 0;

    /// <inheritdoc/>
    public int ClientHeight(MutableNode element) => Q?.ClientHeight(element) ?? 0;

    /// <inheritdoc/>
    public int ScrollWidth(MutableNode element) => Q?.ScrollWidth(element) ?? 0;

    /// <inheritdoc/>
    public int ScrollHeight(MutableNode element) => Q?.ScrollHeight(element) ?? 0;

    private bool IsRoot(MutableNode element) => element == _page.MutableDocument!.DocumentElement;

    /// <inheritdoc/>
    public double ScrollLeft(MutableNode element) => IsRoot(element) ? ViewportScrollX : Q?.ScrollLeft(element) ?? 0;

    /// <inheritdoc/>
    public double ScrollTop(MutableNode element) => IsRoot(element) ? ViewportScrollY : Q?.ScrollTop(element) ?? 0;

    private static ScrollToOptions To(double left, double top, Cssom.ScrollBehavior behavior) => new() { Left = left, Top = top, Behavior = Map(behavior) };

    private static ScrollBehavior Map(Cssom.ScrollBehavior behavior) => behavior switch
    {
        Cssom.ScrollBehavior.Instant => ScrollBehavior.Instant,
        Cssom.ScrollBehavior.Smooth => ScrollBehavior.Smooth,
        _ => ScrollBehavior.Auto,
    };

    /// <inheritdoc/>
    public bool ScrollTo(MutableNode element, double left, double top) => ScrollTo(element, left, top, Cssom.ScrollBehavior.Instant);

    /// <inheritdoc/>
    public bool ScrollTo(MutableNode element, double left, double top, Cssom.ScrollBehavior behavior)
    {
        if (!Sync())
        {
            return false;
        }
        bool moved = IsRoot(element) ? _page.ScrollViewport(To(left, top, behavior)) : _page.ScrollTo(element, To(left, top, behavior));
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
    public bool ScrollViewportTo(double left, double top) => ScrollViewportTo(left, top, Cssom.ScrollBehavior.Instant);

    /// <inheritdoc/>
    public bool ScrollViewportTo(double left, double top, Cssom.ScrollBehavior behavior)
    {
        if (!Sync())
        {
            return false;
        }
        bool moved = _page.ScrollViewport(To(left, top, behavior));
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
        ScrollIntoView(element, block, inline, Cssom.ScrollBehavior.Instant);

    /// <inheritdoc/>
    public bool ScrollIntoView(MutableNode element, ScrollAlignment block, ScrollAlignment inline, Cssom.ScrollBehavior behavior) =>
        ScrollIntoView(element, new ScrollIntoViewOptions { Behavior = Map(behavior), Block = Map(block), Inline = Map(inline) });

    /// <inheritdoc/>
    public bool ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment) =>
        ScrollIntoViewIfNeeded(element, alignment, Cssom.ScrollBehavior.Instant);

    /// <inheritdoc/>
    public bool ScrollIntoViewIfNeeded(MutableNode element, ScrollAlignment alignment, Cssom.ScrollBehavior behavior) =>
        ScrollIntoView(element, new ScrollIntoViewOptions { Behavior = Map(behavior), Block = Map(alignment), Inline = Map(alignment), OnlyIfNeeded = true });

    private bool ScrollIntoView(MutableNode element, in ScrollIntoViewOptions options)
    {
        if (!Sync())
        {
            return false;
        }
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
    public int DispatchPendingScrollEvents()
    {
        if (!Ready())
        {
            return 0;
        }

        // A scroll the page made itself (a smooth step, a scroll into view after layout) moves boxes too.
        if (_page.PendingScrollEventCount > 0)
        {
            _version++;
        }

        return _page.DispatchPendingScrollEvents();
    }

    /// <inheritdoc/>
    public int PendingScrollEventCount => Stopped ? 0 : _page.PendingScrollEventCount;

    private StyledNode StyledOf(MutableNode element)
    {
        if (!Sync())
        {
            return default;
        }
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
        if (Q is not { } q || !q.GetResizeObservation(element, out ResizeObservation r))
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
        if (!Sync())
        {
            result = default;
            return false;
        }
        bool hit = _page.Layout.ComputeIntersection(target, root, Convert(in rootMargin), Convert(in scrollMargin), out IntersectionResult r);
        result = new LayoutIntersection(Convert(r.TargetRect), Convert(r.RootBounds), Convert(r.IntersectionRect), r.IsIntersecting, r.IntersectionRatio, root.IsNull || HasBox(root));
        return hit;
    }

    /// <inheritdoc/>
    public bool CheckVisibility(MutableNode element, in LayoutVisibilityOptions options)
    {
        var o = new CheckVisibilityOptions { CheckOpacity = options.CheckOpacity, CheckVisibilityCss = options.CheckVisibilityCss, ContentVisibilityAuto = options.ContentVisibilityAuto };
        return Q is { } q && q.CheckVisibility(element, in o);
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
        return Ready() ? _page.GetResolvedValue(element, property, pseudo) : null;
    }

    // ---- point queries ----

    /// <inheritdoc/>
    public MutableNode ElementFromPoint(double x, double y, MutableNode root)
    {
        if (!Sync())
        {
            return default;
        }
        // CSSOM View §6.1: the renderer retargets the hit against the root the query is made on.
        return _page.MutableElementFromPoint(x, y, root);
    }

    /// <inheritdoc/>
    public void ElementsFromPoint(double x, double y, List<MutableNode> into)
    {
        into.Clear();
        if (!Sync())
        {
            return;
        }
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
        if (!Sync())
        {
            node = default;
            offset = 0;
            return false;
        }
        return _page.MutableCaretPositionFromPoint(x, y, out node, out offset);
    }

    // ---- pointer capture and the window's place on the screen ----

    /// <inheritdoc/>
    public PointerCaptureOutcome SetPointerCapture(int pointerId, MutableNode element)
    {
        return Ready() ? Map(_page.SetPointerCapture(pointerId, _page.NodeOf(element))) : PointerCaptureOutcome.NotConnected;
    }

    /// <inheritdoc/>
    public PointerCaptureOutcome ReleasePointerCapture(int pointerId, MutableNode element) =>
        Ready() ? Map(_page.ReleasePointerCapture(pointerId, _page.NodeOf(element))) : PointerCaptureOutcome.NoEffect;

    /// <inheritdoc/>
    public bool HasPointerCapture(int pointerId, MutableNode element) => Ready() && _page.HasPointerCapture(pointerId, _page.NodeOf(element));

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
        if (!Sync() || !MayTakeFocus())
        {
            return;
        }

        bool had = !_page.FocusedElement.IsNull;
        try
        {
            _page.Focus(element, preventScroll, focusVisible, Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }
        if (!_page.FocusedElement.IsNull)
        {
            TookFocus(had);
        }

        Touched();
    }

    /// <inheritdoc/>
    public void Blur()
    {
        if (!Sync())
        {
            return;
        }
        try
        {
            _page.Blur(Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return;
        }
        Touched();
    }

    /// <inheritdoc/>
    public bool IsComposing => _page.IsComposing;

    /// <inheritdoc/>
    public string? GetTextValue(MutableNode control)
    {
        if (!Sync())
        {
            return null;
        }
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull || !_page.GetSelection(n, out _, out _) ? null : _page.GetCommittedValue(n);
    }

    /// <inheritdoc/>
    public string? GetValueWithPreedit(MutableNode control)
    {
        if (!Ready())
        {
            return null;
        }
        Node n = _page.NodeOfEventNode(control);
        return n.IsNull || !_page.TryGetPreeditRange(n, out _, out _) ? null : _page.GetValue(n);
    }

    /// <inheritdoc/>
    public string? GetRangeValue(MutableNode control)
    {
        if (!Sync())
        {
            return null;
        }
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
        if (!Sync())
        {
            return;
        }
        Node n = _page.NodeOfEventNode(control);
        if (!n.IsNull)
        {
            try
            {
                _page.SetValue(n, value, Stop);
            }
            catch (OperationCanceledException) when (Stopped)
            {
            }
        }
    }

    /// <inheritdoc/>
    public bool TryGetTextSelection(MutableNode control, out int start, out int end)
    {
        // The selection is state the page holds for a control it already has: pending edits do not move it, so reading it (which every
        // select and selectionchange event does) leaves them to the next rendering update. A value the page has not taken yet does move it.
        Node n = !Stopped && control.IsConnected && !_unshownValues.Contains(control) ? _page.NodeOfEventNode(control) : default;
        if (n.IsNull)
        {
            if (!Sync())
            {
                start = end = 0;
                return false;
            }
            n = _page.NodeOfEventNode(control);
        }

        start = end = 0;
        return !n.IsNull && _page.GetSelection(n, out start, out end);
    }

    /// <inheritdoc/>
    public bool IsTextSelectionBackward(MutableNode control)
    {
        if (!Sync())
        {
            return false;
        }
        Node n = _page.NodeOfEventNode(control);
        // The page's selection is that of the focused control.
        return !n.IsNull && _page.FocusedElement.Equals(n) && _page.DocumentSelection.IsBackward;
    }

    /// <inheritdoc/>
    public void SetTextSelection(MutableNode control, int start, int end)
    {
        if (!Sync())
        {
            return;
        }
        Node n = _page.NodeOfEventNode(control);
        if (!n.IsNull)
        {
            _page.SetSelection(n, start, end, fireSelectEvent: false);
        }
    }

    /// <inheritdoc/>
    public bool ExecCommand(string commandId, string value)
    {
        if (!Sync())
        {
            return false;
        }
        bool ran;
        try
        {
            ran = _page.ExecCommand(commandId, value, out _, Stop);
        }
        catch (OperationCanceledException) when (Stopped)
        {
            return false;
        }
        Touched();
        return ran;
    }

    /// <inheritdoc/>
    public bool TryGetDocumentSelection(out MutableNode anchorNode, out int anchorOffset, out MutableNode focusNode, out int focusOffset)
    {
        // No Sync: this is read while the renderer is dispatching the input that moved the selection, and it holds the selection already.
        if (Stopped)
        {
            (anchorNode, anchorOffset, focusNode, focusOffset) = (default, 0, default, 0);
            return false;
        }
        return _page.TryGetMutableSelection(out anchorNode, out anchorOffset, out focusNode, out focusOffset);
    }

    /// <inheritdoc/>
    public void SetDocumentSelection(MutableNode anchorNode, int anchorOffset, MutableNode focusNode, int focusOffset)
    {
        if (!Sync())
        {
            return;
        }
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
