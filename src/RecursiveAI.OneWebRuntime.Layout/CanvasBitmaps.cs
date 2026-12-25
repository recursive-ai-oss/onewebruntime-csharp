using System;
using System.Threading;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using ImageInfo = OneRender.Painting.ImageInfo;
using IImageSource = OneRender.Painting.IImageSource;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// The images of a OneRender page: an <see cref="ImageStore"/> for the pictures the document refers to, and the bitmaps of its
/// <c>canvas</c> elements (HTML §4.12.5) and the frames of its <c>video</c> elements (HTML §4.8.9), which OneRender draws in the content box like an <c>img</c> through
/// <see cref="IImageSource.TryGetCanvas"/>. Use the same instance as the page's image source and as the rasterizer's image resolver.
/// </summary>
/// <remarks>
/// <para>Wire <see cref="Changed"/> and <see cref="Cleared"/> to <see cref="OneImageCanvasHost.CanvasChanged"/> and
/// <see cref="OneImageCanvasHost.CanvasCleared"/>. A change only marks the bitmap stale and raises <see cref="Invalidated"/>
/// (no style or layout runs); pixels are copied out of the surface when the rasterizer asks
/// for them, so a script drawing a hundred times between frames costs one copy.</para>
/// <para>Every canvas the page is built over gets a handle, whether or not a script has drawn yet, so a later <c>getContext</c> and draw
/// needs no rebuild; a canvas inserted after the page was built asks the page to rebuild once, at its first drawing.</para>
/// <para>Threading: event-loop thread only.</para>
/// </remarks>
public sealed class CanvasBitmaps : IImageSource, IImageResolver
{
    // Handles of canvases start here, far from the small indexes the image store hands out for pictures, and below 0x4000_0000: OneApp
    // wraps a window's image source and takes the handles from there up as those of its own canvases.
    private const int FirstHandle = 0x2000_0000;

    private readonly ImageStore _images;
    private readonly Dictionary<MutableNode, Entry> _byNode = [];
    private readonly Dictionary<int, Entry> _byHandle = [];
    private readonly List<(Node Element, Entry Entry)> _unmapped = [];
    private InteractivePage? _page;
    // Ends the layout of the page's document.
    private CancellationToken _stop;
    private readonly Dictionary<MutableDocument, FrameView> _views = [];
    private int _nextHandle = FirstHandle;

    private sealed class Entry(int handle)
    {
        public ImageHandle Handle = new(handle);
        public ICanvasSurface? Surface;
        public Func<MediaFrame?>? Video;

        // The document that draws the video's showing captions over a picture of a size, and the last one drawn.
        public Func<int, int, string?>? Captions;
        public (string Document, RgbaImage Image)? Overlay;
        public RgbaImage? Image;
        public bool Stale;
        public bool InPage;
        public int ReportedWidth, ReportedHeight;
    }

    /// <summary>
    /// Raised after the pixels behind a canvas handle changed and kept their place in the page. A host that keeps a retained display list passes the
    /// handle to <see cref="OneRender.LivePage.InvalidateImage(ImageHandle)"/>; a host that paints the page afresh each time (<c>HtmlPage.Paint</c>) needs nothing, because the next
    /// rasterization asks for the pixels again.
    /// </summary>
    public event Action<ImageHandle>? Invalidated;

    /// <summary>
    /// Raised when the bitmap of a canvas the page already knows has another size than the page was told; the canvas has a new handle. A host whose
    /// page takes the size from what <see cref="IImageSource.TryGetCanvas"/> reports (not from the element's attributes) has to lay the page out again,
    /// which asks the source once more.
    /// </summary>
    public event Action? SizeChanged;

    /// <summary>Creates the source over an image store.</summary>
    /// <param name="images">The store that answers for every address that is not a canvas.</param>
    /// <exception cref="ArgumentNullException"><paramref name="images"/> is null.</exception>
    public CanvasBitmaps(ImageStore images)
    {
        ArgumentNullException.ThrowIfNull(images);
        _images = images;
    }

    /// <summary>The store behind the pictures of the document; the natural-size lookups of the page read it too.</summary>
    public ImageStore Images => _images;

    /// <summary>Tells the source which page it serves, so canvases the page asked about while it was being made are matched to their elements and drawing can repaint. Set once.</summary>
    /// <param name="page">The page made over the document.</param>
    public void Attach(InteractivePage page) => Attach(page, default);

    internal void Attach(InteractivePage page, CancellationToken stop)
    {
        _stop = stop;
        ArgumentNullException.ThrowIfNull(page);
        _page = page;
        Map(page, _unmapped);
    }

    // Matches the canvases a page asked about while it was being made to their mutable nodes.
    private void Map(InteractivePage page, List<(Node Element, Entry Entry)> unmapped)
    {
        foreach ((Node element, Entry entry) in unmapped)
        {
            MutableNode node = page.MutableNodeOf(element);
            if (node.IsNull)
            {
                continue;
            }

            // A script that drew before the page existed has an entry of its own; the page's handle takes over its bitmap.
            if (_byNode.TryGetValue(node, out Entry? drawn) && !ReferenceEquals(drawn, entry))
            {
                entry.Surface = drawn.Surface;
                entry.Stale = drawn.Stale;
                _ = _byHandle.Remove(drawn.Handle.Value);
            }

            _byNode[node] = entry;
        }

        unmapped.Clear();
    }

    // The canvases of a document that was unloaded.
    internal void Detach(MutableDocument document)
    {
        if (_page is { } page && ReferenceEquals(page.MutableDocument, document))
        {
            _page = null;
        }

        _ = _views.Remove(document);

        foreach ((MutableNode node, Entry entry) in _byNode)
        {
            if (ReferenceEquals(node.Document, document))
            {
                _ = _byNode.Remove(node);
                _ = _byHandle.Remove(entry.Handle.Value);
            }
        }

        _unmapped.Clear();
    }

    /// <inheritdoc/>
    public bool TryGetImage(string address, out ImageInfo image) => _images.TryGetImage(address, out image);

    /// <inheritdoc/>
    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image) => _images.TryGetImage(address, storedOrientation, out image);

    // An SVG picture with only a viewBox has a ratio and no size; the store's own answer is the interface's default otherwise.
    bool IImageSource.TryGetImageRatio(string address, out double ratio) => ((IImageSource)_images).TryGetImageRatio(address, out ratio);

    // Animated pictures move with the page's clock. A frame's view (FrameView) does not pass these on: one store has one clock, the
    // top page's.
    bool IImageSource.AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs) => ((IImageSource)_images).AdvanceAnimatedImages(nowMs, paused, out nextMs);

    void IImageSource.NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView) => ((IImageSource)_images).NoteImageVisibility(drawn, inView);

    /// <inheritdoc/>
    public bool TryGetCanvas(Node element, out ImageInfo image) => TryGetCanvas(element, _page, _unmapped, out image);

    private bool TryGetCanvas(Node element, InteractivePage? serving, List<(Node Element, Entry Entry)> unmapped, out ImageInfo image)
    {
        if (element.LocalName == "video")
        {
            MutableNode video = serving?.MutableNodeOf(element) ?? default;
            if (!video.IsNull && _byNode.TryGetValue(video, out Entry? shown) && shown.Video?.Invoke() is { } frame)
            {
                shown.InPage = true;
                shown.ReportedWidth = frame.Width;
                shown.ReportedHeight = frame.Height;
                image = new ImageInfo(shown.Handle, frame.Width, frame.Height);
                return true;
            }

            image = default;
            return false;
        }

        if (element.LocalName != "canvas")
        {
            image = default;
            return false;
        }

        Entry entry;
        if (serving is { } page)
        {
            MutableNode node = page.MutableNodeOf(element);
            if (node.IsNull)
            {
                image = default;
                return false;
            }

            if (!_byNode.TryGetValue(node, out Entry? known))
            {
                known = New();
                _byNode[node] = known;
            }

            entry = known;
        }
        else
        {
            // The page is still being made: remember the element until Attach can name its mutable node.
            entry = New();
            unmapped.Add((element, entry));
        }

        entry.InPage = true;
        // The natural size comes from the width and height attributes; the size given here only matters to a host without them.
        entry.ReportedWidth = entry.Surface?.Width ?? 300;
        entry.ReportedHeight = entry.Surface?.Height ?? 150;
        image = new ImageInfo(entry.Handle, entry.ReportedWidth, entry.ReportedHeight);
        return true;
    }

    private Entry New()
    {
        var entry = new Entry(_nextHandle++);
        _byHandle[entry.Handle.Value] = entry;
        return entry;
    }

    /// <inheritdoc/>
    public RgbaImage? Resolve(ImageHandle handle)
    {
        if (!_byHandle.TryGetValue(handle.Value, out Entry? entry))
        {
            return _images.Resolve(handle);
        }

        if (entry.Video is { } video)
        {
            if (entry.Stale && video() is { Width: > 0, Height: > 0 } frame)
            {
                if (entry.Image is null || entry.Image.Width != frame.Width || entry.Image.Height != frame.Height)
                {
                    entry.Image = new RgbaImage(frame.Width, frame.Height, new byte[checked(frame.Width * frame.Height * 4)]);
                }

                frame.CopyRgba(entry.Image.Pixels);
                DrawCaptions(entry, entry.Image);
                entry.Stale = false;
            }

            return entry.Image;
        }

        if (entry.Surface is not { } surface || surface.Width <= 0 || surface.Height <= 0)
        {
            // Nothing drawn yet (or the bitmap was just reset): a transparent bitmap of the size the page was told, so a host that copies the pixels when
            // it first asks (OneApp does, and shows nothing for a handle without pixels) has a picture to refresh when the first draw comes.
            if (!entry.InPage || entry.ReportedWidth <= 0 || entry.ReportedHeight <= 0)
            {
                return null;
            }

            if (entry.Image is null || entry.Image.Width != entry.ReportedWidth || entry.Image.Height != entry.ReportedHeight)
            {
                entry.Image = new RgbaImage(entry.ReportedWidth, entry.ReportedHeight, new byte[checked(entry.ReportedWidth * entry.ReportedHeight * 4)]);
            }

            return entry.Image;
        }

        if (entry.Stale || entry.Image is null)
        {
            if (entry.Image is null || entry.Image.Width != surface.Width || entry.Image.Height != surface.Height)
            {
                entry.Image = new RgbaImage(surface.Width, surface.Height, new byte[checked(surface.Width * surface.Height * 4)]);
            }

            surface.GetPixels(0, 0, surface.Width, surface.Height, entry.Image.Pixels);
            entry.Stale = false;
        }

        return entry.Image;
    }

    private static void DrawCaptions(Entry entry, RgbaImage picture)
    {
        if (entry.Captions?.Invoke(picture.Width, picture.Height) is not { } document)
        {
            entry.Overlay = null;
            return;
        }

        if (entry.Overlay is not { } overlay || overlay.Document != document || overlay.Image.Width != picture.Width || overlay.Image.Height != picture.Height)
        {
            overlay = (document, HtmlRender.ToImage(document, new HtmlRenderOptions { Width = picture.Width, Height = picture.Height, PageColor = default, ScriptingEnabled = false }));
            entry.Overlay = overlay;
        }

        byte[] from = overlay.Image.Pixels, to = picture.Pixels;
        for (int i = 0; i + 3 < from.Length && i + 3 < to.Length; i += 4)
        {
            int alpha = from[i + 3];
            if (alpha != 0)
            {
                to[i] = (byte)(((from[i] * alpha) + (to[i] * (255 - alpha)) + 127) / 255);
                to[i + 1] = (byte)(((from[i + 1] * alpha) + (to[i + 1] * (255 - alpha)) + 127) / 255);
                to[i + 2] = (byte)(((from[i + 2] * alpha) + (to[i + 2] * (255 - alpha)) + 127) / 255);
                to[i + 3] = (byte)Math.Max(to[i + 3], alpha);
            }
        }
    }

    // A video element shows another frame, or none any more. True when the page was laid out again for it: the first frame, another
    // size, or no frame.
    internal bool ShowVideo(InteractivePage page, MutableNode video, Func<MediaFrame?> source, Func<int, int, string?>? captions, CancellationToken stop)
    {
        MediaFrame? frame = source();
        if (!_byNode.TryGetValue(video, out Entry? entry))
        {
            if (frame is null)
            {
                return false;
            }

            entry = New();
            _byNode[video] = entry;
        }

        entry.Video = source;
        entry.Captions = captions;
        entry.Stale = true;
        int width = frame?.Width ?? 0, height = frame?.Height ?? 0;
        if (width == entry.ReportedWidth && height == entry.ReportedHeight)
        {
            Invalidated?.Invoke(entry.Handle);
            return false;
        }

        // A new handle, as for a canvas of another size: a host may keep what it first saw behind one.
        _ = _byHandle.Remove(entry.Handle.Value);
        if (frame is null)
        {
            // Nothing to show: the copied pixels go too.
            _ = _byNode.Remove(video);
            Arrived(page, stop);
            SizeChanged?.Invoke();
            return true;
        }

        entry.Handle = new ImageHandle(_nextHandle++);
        _byHandle[entry.Handle.Value] = entry;
        entry.ReportedWidth = width;
        entry.ReportedHeight = height;
        Arrived(page, stop);
        SizeChanged?.Invoke();
        return true;
    }

    /// <summary>Records that the bitmap of a canvas changed and has the page repaint the items that draw it.</summary>
    /// <param name="canvas">The canvas element.</param>
    /// <param name="surface">Its bitmap.</param>
    public void Changed(HTMLCanvasElement canvas, ICanvasSurface surface)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(surface);
        Entry? entry = EntryOf(canvas);
        if (entry is null)
        {
            return;
        }

        entry.Surface = surface;
        entry.Stale = true;
        Show(canvas, entry);
    }

    /// <summary>Records that a canvas's bitmap was replaced by a transparent one of another size (HTML §4.12.5 "set bitmap dimensions"), so it shows nothing until the next draw.</summary>
    /// <param name="canvas">The canvas element.</param>
    public void Cleared(HTMLCanvasElement canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (EntryOf(canvas) is { } entry)
        {
            entry.Surface = null;
            entry.Image = null;
            Show(canvas, entry);
        }
    }

    private Entry? EntryOf(HTMLCanvasElement canvas)
    {
        MutableNode node = canvas.MNode;
        if (_byNode.TryGetValue(node, out Entry? entry))
        {
            return entry;
        }

        if (!canvas.IsConnected)
        {
            // A canvas outside the document is not drawn; its bitmap is asked for when it is inserted and the page is built again.
            return null;
        }

        if (_byNode.Count >= SweepAt)
        {
            Sweep();
        }

        // Drawn before the page exists, or inserted after the page was built: the page asks again for every canvas when it is laid out from the document.
        entry = New();
        _byNode[node] = entry;
        return entry;
    }

    // Canvases that left the document no longer need their bitmaps.
    private const int SweepAt = 256;

    private void Sweep()
    {
        List<MutableNode>? gone = null;
        foreach (KeyValuePair<MutableNode, Entry> pair in _byNode)
        {
            // A canvas that was dropped altogether may have been released by now.
            if (pair.Key.IsStale || !pair.Key.IsConnected)
            {
                (gone ??= []).Add(pair.Key);
            }
        }

        if (gone is null)
        {
            return;
        }

        foreach (MutableNode node in gone)
        {
            _ = _byHandle.Remove(_byNode[node].Handle.Value);
            _ = _byNode.Remove(node);
        }
    }

    // Lays the page out again for a new picture, unless its document has ended.
    private static void Arrived(InteractivePage page, CancellationToken stop)
    {
        if (stop.IsCancellationRequested)
        {
            return;
        }

        try
        {
            // Pending edits first: the renderer would lay them out without the token.
            if (page.HasPendingChanges)
            {
                _ = page.Flush(stop);
            }

            _ = page.ImageAvailable(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    private void Show(HTMLCanvasElement canvas, Entry entry)
    {
        MutableDocument? document = canvas.MNode.Document;
        FrameView? view = document is null ? null : _views.GetValueOrDefault(document);
        if ((view?.Page ?? (_page is { } top && ReferenceEquals(top.MutableDocument, document) ? top : null)) is not { } page)
        {
            return;
        }
        CancellationToken stop = view?.Page is not null ? view.Stop : _stop;

        if (entry.InPage)
        {
            if (SizeChanged is not null && entry.Surface is { } surface && (surface.Width != entry.ReportedWidth || surface.Height != entry.ReportedHeight))
            {
                // The page was told another size. A host that keeps what it first saw behind a handle (OneApp mirrors the pixels per handle) needs a new
                // handle with the new size and the page laid out again, which asks this source once more.
                _ = _byHandle.Remove(entry.Handle.Value);
                entry.Handle = new ImageHandle(_nextHandle++);
                _byHandle[entry.Handle.Value] = entry;
                entry.ReportedWidth = surface.Width;
                entry.ReportedHeight = surface.Height;
                // The page asks every canvas again when it is laid out again.
                Arrived(page, stop);
                view?.Changed?.Invoke();
                SizeChanged?.Invoke();
                return;
            }

            Invalidated?.Invoke(entry.Handle);
        }
        else if (canvas.IsConnected)
        {
            // The page has not asked for this canvas yet: it learns of it when it is laid out again from the document.
            Arrived(page, stop);
            view?.Changed?.Invoke();
        }
    }

    // The images of one frame's page: the same store and bitmaps, so the embedding page's rasterizer resolves its handles.
    internal sealed class FrameView(CanvasBitmaps canvases) : IImageSource
    {
        private readonly List<(Node Element, Entry Entry)> _unmapped = [];

        public InteractivePage? Page { get; private set; }

        // Called when the frame's page was laid out again for a canvas.
        public Action? Changed { get; set; }

        public CancellationToken Stop { get; private set; }

        public void Attach(InteractivePage page, CancellationToken stop)
        {
            Page = page;
            Stop = stop;
            canvases._views[page.MutableDocument!] = this;
            canvases.Map(page, _unmapped);
        }

        public bool TryGetImage(string address, out ImageInfo image) => canvases._images.TryGetImage(address, out image);

        public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image) => canvases._images.TryGetImage(address, storedOrientation, out image);

        public bool TryGetImageRatio(string address, out double ratio) => ((IImageSource)canvases._images).TryGetImageRatio(address, out ratio);

        public bool TryGetCanvas(Node element, out ImageInfo image) => canvases.TryGetCanvas(element, Page, _unmapped, out image);
    }
}
