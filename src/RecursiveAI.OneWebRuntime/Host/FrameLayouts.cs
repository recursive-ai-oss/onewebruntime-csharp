using System;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Host;

// What a layout provider that paints and drives the frames of its document needs from the document, and tells it.
internal interface IEmbeddingLayout
{
    void Attach(Dom.DomHost document);

    // What the frame element shows changed, or another document took its place.
    void FrameChanged(MutableNode element);

    // The element of the frame whose document has the focused element; the null node when none has.
    MutableNode FocusedFrame { get; }
}

/// <summary>
/// A factory <see cref="ILayoutProviderFactory.ForFrame"/> returns that can follow the frame element's <c>scrolling</c> attribute. A host that
/// wraps another factory implements this too and passes the call on.
/// </summary>
public interface IFrameLayoutFactory : ILayoutProviderFactory
{
    /// <summary>Called once, before the first <see cref="ILayoutProviderFactory.Create"/>.</summary>
    /// <param name="disabled">True while the element turns its frame's scroll bars off; read when a document of the frame is laid out.</param>
    void FollowScrolling(Func<bool> disabled);
}

// A layout provider that draws the pictures of video elements and the built-in controls of media elements.
internal interface IVideoLayout
{
    // The element shows another frame, or none any more; frame gives the current one whenever it is painted.
    void VideoChanged(MutableNode video, Func<MediaFrame?> frame);

    // What script or the player says about a media element changed: the built-in controls follow it.
    void MediaElementChanged(Html.HTMLMediaElement element);
}
