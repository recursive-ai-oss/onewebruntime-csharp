using System;
using System.Collections.Generic;
using System.Linq;
using OneRender;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Node = RecursiveAI.OneHtml.Node;

namespace RecursiveAI.OneWebRuntime.Layout;

// Frames: the renderer paints and drives the page of each frame's own layout (HtmlPageOptions.FrameHost). Every frame's document keeps its
// own provider; this one finds it, keeps it up to date with its own, and is told when it has to be painted again.
public sealed partial class OneRenderLayoutProvider : IEmbeddingLayout, IVideoLayout
{
    // Where the pictures of canvases and videos are kept; null when the factory has none.
    internal CanvasBitmaps? Bitmaps { get; set; }

    void IVideoLayout.VideoChanged(MutableNode video, Func<MediaFrame?> frame)
    {
        if (Bitmaps is not { } bitmaps)
        {
            return;
        }

        if (!Sync())
        {
            return;
        }

        Func<int, int, string?>? captions = _document?.Wrap(video) is Html.HTMLVideoElement element ? (width, height) => Captions.Document(element, width, height) : null;
        if (bitmaps.ShowVideo(_page, video, frame, captions, Stop))
        {
            Touched();
        }
    }

    /// <summary>
    /// Shows the host's own picture in a <c>video</c> element, for instance the text saying why it cannot be played. It takes the place of a frame: the
    /// element's <c>object-fit</c> applies and script sees nothing of it. A player that shows a frame of its own, or is taken away, replaces it.
    /// Call it on the page's event-loop thread.
    /// </summary>
    /// <param name="video">The <c>video</c> element of this layout's document.</param>
    /// <param name="picture">The picture, or null to take it away. Its <see cref="MediaFrame.Id"/> is what says that it changed.</param>
    public void ShowVideoPicture(MutableNode video, MediaFrame? picture)
    {
        if (video.IsNull || video.LocalName != "video")
        {
            throw new ArgumentException("Not a video element.", nameof(video));
        }

        ((IVideoLayout)this).VideoChanged(video, () => picture);
    }

    private DomHost? _document;

    private MediaControls? _controls;

    void IVideoLayout.MediaElementChanged(Html.HTMLMediaElement element)
    {
        if (_document is null || !Sync())
        {
            return;
        }

        if (_controls is null)
        {
            _controls = new MediaControls(_page, _document);
            _page.MediaHost = _controls;
        }

        _controls.Push(element);
        if (_page.NeedsMediaPaint)
        {
            Touched();
        }
    }

    // The layout last shown in each frame element.
    private readonly Dictionary<MutableNode, OneRenderLayoutProvider> _frames = [];
    private OneRenderLayoutProvider? _embedder;
    private MutableNode _embedderElement;
    private bool _updatingFrames;

    void IEmbeddingLayout.Attach(DomHost document) => _document = document;

    private Navigable? Shown => _document?.Scripting?.Navigable;

    void IEmbeddingLayout.FrameChanged(MutableNode element)
    {
        Node node = element.IsNull || !Ready() ? default : _page.NodeOfEventNode(element);
        if (!node.IsNull)
        {
            _page.InvalidateFrame(node);
        }

        Changed?.Invoke();
        NotifyEmbedder();
    }

    private void NotifyEmbedder() => ((IEmbeddingLayout?)_embedder)?.FrameChanged(_embedderElement);

    MutableNode IEmbeddingLayout.FocusedFrame
    {
        get
        {
            foreach (Navigable child in Shown?.Children ?? [])
            {
                if (LayoutOf(child) is { } frame && (!frame._page.FocusedElement.IsNull || !((IEmbeddingLayout)frame).FocusedFrame.IsNull))
                {
                    return child.FrameElement;
                }
            }

            return default;
        }
    }

    private static OneRenderLayoutProvider? LayoutOf(Navigable navigable) => navigable.ActiveContext.Dom?.CreatedLayout as OneRenderLayoutProvider;

    // The other documents of this page that have a focused element.
    private List<OneRenderLayoutProvider> FocusedElsewhere()
    {
        var found = new List<OneRenderLayoutProvider>();
        if (Shown is { } shown)
        {
            Collect(shown.Top);
        }

        return found;

        void Collect(Navigable navigable)
        {
            if (LayoutOf(navigable) is { } layout && !ReferenceEquals(layout, this) && !layout._page.FocusedElement.IsNull)
            {
                found.Add(layout);
            }

            foreach (Navigable child in navigable.Children)
            {
                Collect(child);
            }
        }
    }

    // A frame's script does not take the keys from a document of another origin unless the user is acting in the frame, so an embedded
    // page cannot collect what is typed into the page around it.
    private bool MayTakeFocus() =>
        Shown is not { Parent: not null } || _document!.Scripting is not { } asker || asker.HasUserActivation
        || FocusedElsewhere().TrueForAll(other => other._document?.Scripting is { } holder && OriginAccess.SameOrigin(asker, holder));

    // Script focused an element here: one document of a page has focus at a time (HTML §6.6).
    private void TookFocus(bool hadFocus)
    {
        if (Shown is not { } shown)
        {
            return;
        }

        foreach (OneRenderLayoutProvider other in FocusedElsewhere())
        {
            using IDisposable? scope = other._document?.Scripting?.MakeCurrent();
            other.Blur();
        }

        if (LayoutOf(shown.Top) is { } top && (shown.Parent is null || !hadFocus))
        {
            top._scriptFocus = shown.Parent is null ? null : this;
        }
    }

    // The frame that script gave focus, which the renderer does not know has the keys.
    private OneRenderLayoutProvider? _scriptFocus;

    internal void PointerPressed() => _scriptFocus = null;

    // The document whose page takes the next keys. The renderer routes keys to a frame the user clicked or tabbed into itself; a frame
    // focused by its own script, or by focus() on its element, is reached here.
    internal OneRenderLayoutProvider KeyTarget(bool tab)
    {
        Node focused = Ready() ? _page.FocusedElement : default;
        if (!focused.IsNull)
        {
            MutableNode element = _page.MutableNodeOf(focused);
            return !tab && !element.IsNull && Shown?.ChildFor(element) is { } child && LayoutOf(child) is { } inner ? inner.KeyTarget(tab) : this;
        }

        return _scriptFocus is { Shown: { IsDetached: false } frame } target && ReferenceEquals(LayoutOf(frame), target) && !target._page.FocusedElement.IsNull
            ? target
            : this;
    }

    bool Host.IMediaControlsLayout.IsOnMediaControls(MutableNode media, double x, double y)
    {
        Node node = Ready() ? _page.NodeOfEventNode(media) : default;
        if (node.IsNull)
        {
            return false;
        }

        // An audio element is all controls. A video's are a panel along its bottom, from the top of the highest control down.
        double top = double.PositiveInfinity;
        foreach (MediaControlInfo control in _page.GetMediaControls(node))
        {
            if (media.LocalName == "audio")
            {
                return true;
            }

            top = Math.Min(top, control.Bounds.Y);
        }

        return y >= top;
    }

    // Brings the frames' layouts up to date, outermost first (HTML "update the rendering" takes documents in that order), so that painting
    // and input find them ready. A frame whose size changed is resized here, never while the renderer asks for its page.
    // The video whose painted full-screen button is at this point of the viewport, here or in a frame.
    internal Dom.Element? FullscreenButtonAt(double x, double y)
    {
        if (_document is not { Scripting.Navigable: { } navigable } document)
        {
            return null;
        }

        MutableNode hit = Stopped ? default : ElementFromPoint(x, y, document.Document.Root);
        if (hit.IsNull)
        {
            return null;
        }

        if (navigable.ChildFor(hit) is { ActiveContext.Dom.Layout: OneRenderLayoutProvider inner } && TryGetBoxMetrics(hit, out BoxMetrics box))
        {
            LayoutRect border = GetBoundingClientRect(hit);
            return inner.FullscreenButtonAt(x - border.X - box.BorderLeft - box.PaddingLeft, y - border.Y - box.BorderTop - box.PaddingTop);
        }

        if (hit.LocalName != "video")
        {
            return null;
        }

        foreach (MediaControlInfo control in _page.GetMediaControls(_page.NodeOf(hit)))
        {
            var b = control.Bounds;
            if (control.Kind == MediaControlKind.Fullscreen && !control.Disabled && x >= b.X && y >= b.Y && x < b.X + b.Width && y < b.Y + b.Height)
            {
                return document.Wrap(hit) as Dom.Element;
            }
        }

        return null;
    }

    private readonly List<Navigable> _children = [];

    private void RemoveGoneFrames(List<Navigable> children)
    {
        List<MutableNode>? gone = null;
        foreach (MutableNode element in _frames.Keys)
        {
            bool shown = false;
            for (int i = 0; i < children.Count && !shown; i++)
            {
                shown = children[i].FrameElement == element;
            }

            if (!shown)
            {
                (gone ??= []).Add(element);
            }
        }

        if (gone is not null)
        {
            foreach (MutableNode element in gone)
            {
                _frames.Remove(element);
            }
        }
    }

    internal void UpdateFrames()
    {
        if (_updatingFrames || (_frames.Count == 0 && Shown is not { Children.Count: > 0 }))
        {
            return;
        }

        _updatingFrames = true;
        try
        {
            // A copy, since laying a frame out can change the list; kept, so a step over unchanged frames makes nothing.
            List<Navigable> children = _children;
            children.Clear();
            if (Shown is { } shown)
            {
                for (int i = 0; i < shown.Children.Count; i++)
                {
                    children.Add(shown.Children[i]);
                }
            }

            if (_frames.Count > 0)
            {
                RemoveGoneFrames(children);
            }

            foreach (Navigable child in children)
            {
                if (child.IsDetached || child.ActiveContext.Dom?.Layout is not OneRenderLayoutProvider layout)
                {
                    continue;
                }

                MutableNode element = child.FrameElement;
                bool replaced = !_frames.TryGetValue(element, out OneRenderLayoutProvider? known) || !ReferenceEquals(known, layout);
                _frames[element] = layout;
                layout._embedder = this;
                layout._embedderElement = element;
                layout.UpdateStyleAndLayout();
                if (replaced)
                {
                    ((IEmbeddingLayout)this).FrameChanged(element);
                }
            }
        }
        finally
        {
            // Frames that have gone are not held on to.
            _children.Clear();
            _updatingFrames = false;
        }
    }

    // After input: a frame the renderer scrolled or edited has events to fire and observers to run in its own document.
    internal void TouchFrames()
    {
        foreach (OneRenderLayoutProvider frame in _frames.Values.ToArray())
        {
            if (frame._page.PendingScrollEventCount > 0 || frame._page.HasPendingChanges)
            {
                frame.Touched();
            }

            frame.TouchFrames();
        }
    }

    // The page of the frame element, as laid out last; false leaves an element that is no frame of this document to the renderer.
    private bool TryGetFrame(Node element, out InteractivePage? page)
    {
        page = null;
        if (Shown is not { } shown)
        {
            return false;
        }

        MutableNode node = _page.MutableNodeOf(element);
        if (!node.IsNull && shown.ChildFor(node) is { } child && _frames.TryGetValue(node, out OneRenderLayoutProvider? layout) && !layout.Stopped
            && ReferenceEquals(layout._document, child.ActiveContext.Dom))
        {
            page = layout._page;
        }

        return true;
    }

    // One per factory-made page: the renderer asks before there is a provider to answer.
    internal sealed class FrameHost : IFrameHost
    {
        private InteractivePage? _blank;

        public OneRenderLayoutProvider? Provider { get; set; }

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = null!;
            if (element.LocalName != "iframe" || Provider is not { } provider || !provider.TryGetFrame(element, out InteractivePage? frame))
            {
                return false;
            }

            // A frame with nothing to show yet (or refused one) stays empty: the renderer must not load its srcdoc or src itself.
            // Its fonts are its own: building a page takes the @font-face rules of whatever else uses the same catalog away.
            page = frame ?? (_blank ??= InteractivePage.Create(string.Empty, new HtmlPageOptions(PackagedFonts.CreateProvider())));
            return true;
        }
    }
}
