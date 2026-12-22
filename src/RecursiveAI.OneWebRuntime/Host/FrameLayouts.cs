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

// A frame's layout factory that can follow the element's scrolling="no".
internal interface IFrameLayoutFactory
{
    Func<bool> ScrollingDisabled { set; }
}

// A layout provider that draws the pictures of video elements.
internal interface IVideoLayout
{
    // The element shows another frame, or none any more; frame gives the current one whenever it is painted.
    void VideoChanged(MutableNode video, Func<MediaFrame?> frame);
}
