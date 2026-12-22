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
using RecursiveAI.OneWebRuntime.Navigation;
using Node = RecursiveAI.OneHtml.Node;

namespace RecursiveAI.OneWebRuntime.Layout;

// Frames: the renderer paints and drives the page of each frame's own layout (HtmlPageOptions.FrameHost). Every frame's document keeps its
// own provider; this one finds it, keeps it up to date with its own, and is told when it has to be painted again.
public sealed partial class OneRenderLayoutProvider : IEmbeddingLayout
{
    private DomHost? _document;

    // The layout last shown in each frame element.
    private readonly Dictionary<MutableNode, OneRenderLayoutProvider> _frames = [];
    private OneRenderLayoutProvider? _embedder;
    private MutableNode _embedderElement;
    private bool _updatingFrames;

    void IEmbeddingLayout.Attach(DomHost document) => _document = document;

    private Navigable? Shown => _document?.Scripting?.Navigable;

    void IEmbeddingLayout.FrameChanged(MutableNode element)
    {
        Node node = element.IsNull ? default : _page.NodeOfEventNode(element);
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
            foreach (KeyValuePair<MutableNode, OneRenderLayoutProvider> frame in _frames)
            {
                if (!frame.Value._page.FocusedElement.IsNull || !((IEmbeddingLayout)frame.Value).FocusedFrame.IsNull)
                {
                    return frame.Key;
                }
            }

            return default;
        }
    }

    // Brings the frames' layouts up to date, outermost first (HTML "update the rendering" takes documents in that order), so that painting
    // and input find them ready. A frame whose size changed is resized here, never while the renderer asks for its page.
    internal void UpdateFrames()
    {
        if (_updatingFrames || (_frames.Count == 0 && Shown is not { Children.Count: > 0 }))
        {
            return;
        }

        _updatingFrames = true;
        try
        {
            Navigable[] children = Shown?.Children.ToArray() ?? [];
            foreach (MutableNode gone in _frames.Keys.Where(k => !children.Any(c => c.FrameElement == k)).ToArray())
            {
                _frames.Remove(gone);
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
        if (!node.IsNull && shown.ChildFor(node) is { } child && _frames.TryGetValue(node, out OneRenderLayoutProvider? layout)
            && ReferenceEquals(layout._document, child.ActiveContext.Dom))
        {
            page = layout._page;
        }

        return true;
    }

    // One per factory-made page: the renderer asks before there is a provider to answer.
    internal sealed class FrameHost(IFontProvider fonts) : IFrameHost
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
            page = frame ?? (_blank ??= InteractivePage.Create(string.Empty, new HtmlPageOptions(fonts)));
            return true;
        }
    }
}
