using RecursiveAI.OneWebRuntime.Media;

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Navigator
    {
        private MediaCapabilities? _mediaCapabilities;

        /// <summary><c>navigator.mediaCapabilities</c>.</summary>
        public virtual partial MediaCapabilities MediaCapabilities => _mediaCapabilities ??= MediaCapabilities.Create();
    }

    public partial class AudioTrack
    {
        /// <summary><c>sourceBuffer</c>: null, no tracks are listed.</summary>
        public virtual partial SourceBuffer? SourceBuffer => null;
    }

    public partial class VideoTrack
    {
        /// <summary><c>sourceBuffer</c>: null, no tracks are listed.</summary>
        public virtual partial SourceBuffer? SourceBuffer => null;
    }

    public partial class TextTrack
    {
        /// <summary><c>sourceBuffer</c>: null.</summary>
        public virtual partial SourceBuffer? SourceBuffer => null;
    }

    public partial class WorkerNavigator
    {
        private MediaCapabilities? _mediaCapabilities;

        /// <summary><c>navigator.mediaCapabilities</c>.</summary>
        public virtual partial MediaCapabilities MediaCapabilities => _mediaCapabilities ??= MediaCapabilities.Create();
    }
}
