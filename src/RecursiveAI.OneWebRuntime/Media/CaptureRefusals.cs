using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Media
{
    /// <summary><c>MediaDevices</c> (Media Capture and Streams) of a browser with no camera, microphone or speaker to tell of.</summary>
    public partial class MediaDevices
    {
        private readonly ScriptingContext? _context;

        internal MediaDevices(ScriptingContext context)
            : this() => _context = context;

        /// <summary><c>enumerateDevices()</c>: an empty list.</summary>
        public virtual partial Task<IReadOnlyList<MediaDeviceInfo>> EnumerateDevices() => Task.FromResult<IReadOnlyList<MediaDeviceInfo>>([]);

        /// <summary><c>getUserMedia(constraints)</c>: rejects with <c>NotFoundError</c>, or a TypeError when neither audio nor video is asked for.</summary>
        public virtual partial Task<object?> GetUserMedia(object? constraints)
        {
            bool asked = constraints is JsValue { AsObject: { } wanted } && _context is { } context
                && (JsRealm.ToBoolean(context.Realm.Js.Get(wanted, "audio")) || JsRealm.ToBoolean(context.Realm.Js.Get(wanted, "video")));
            return Refused.With<object?>(asked
                ? new DomException("Requested device not found.", "NotFoundError")
                : WebErrors.TypeError("At least one of audio and video must be requested."));
        }
    }

    /// <summary><c>MediaRecorder</c> (MediaStream Recording): there are no media streams to record.</summary>
    public partial class MediaRecorder
    {
        /// <summary><c>isTypeSupported(type)</c>: false.</summary>
        public static partial bool IsTypeSupported(string type) => false;
    }

    /// <summary><c>MediaSession</c> (Media Session): keeps what a page tells it. There are no media keys or notification, so no action is ever asked.</summary>
    public partial class MediaSession
    {
        private readonly Dictionary<MediaSessionAction, MediaSessionActionHandler> _handlers = [];

        internal static MediaSession Make() => new();

        private MediaMetadata? _metadata;

        /// <summary><c>metadata</c>.</summary>
        public virtual partial MediaMetadata? Metadata
        {
            get => _metadata;
            set => _metadata = value;
        }

        private MediaSessionPlaybackState _playbackState;

        /// <summary><c>playbackState</c>.</summary>
        public virtual partial MediaSessionPlaybackState PlaybackState
        {
            get => _playbackState;
            set => _playbackState = value;
        }

        /// <summary><c>setActionHandler(action, handler)</c>.</summary>
        public virtual partial void SetActionHandler(MediaSessionAction action, MediaSessionActionHandler? handler)
        {
            if (handler is null)
            {
                _handlers.Remove(action);
            }
            else
            {
                _handlers[action] = handler;
            }
        }

        /// <summary><c>setPositionState(state)</c>: the state is checked.</summary>
        /// <exception cref="ArgumentException">The duration, position or playback rate is not possible.</exception>
        public virtual partial void SetPositionState(MediaPositionState? state)
        {
            if (state is null || (state.Duration is null && state.Position is null && state.PlaybackRate is null))
            {
                return;
            }

            if (state.Duration is not { } duration || !(duration >= 0))
            {
                throw WebErrors.TypeError("The duration must be given and not be negative.");
            }

            if (state.Position is { } position && !(position >= 0 && position <= duration))
            {
                throw WebErrors.TypeError("The position must be within the duration.");
            }

            if (state.PlaybackRate == 0)
            {
                throw WebErrors.TypeError("The playback rate cannot be zero.");
            }
        }
    }

    /// <summary><c>MediaMetadata</c> (Media Session).</summary>
    public partial class MediaMetadata
    {
        private partial void Construct(MediaMetadataInit? init)
        {
            Title = init?.Title ?? "";
            Artist = init?.Artist ?? "";
            Album = init?.Album ?? "";
            var artwork = new List<object>();
            foreach (MediaImage image in init?.Artwork ?? [])
            {
                artwork.Add(new Dictionary<string, object?>(StringComparer.Ordinal) { ["src"] = image.Src, ["sizes"] = image.Sizes, ["type"] = image.Type });
            }

            Artwork = artwork;
        }

        private string _title = "";

        /// <summary><c>title</c>.</summary>
        public virtual partial string Title
        {
            get => _title;
            set => _title = value;
        }

        private string _artist = "";

        /// <summary><c>artist</c>.</summary>
        public virtual partial string Artist
        {
            get => _artist;
            set => _artist = value;
        }

        private string _album = "";

        /// <summary><c>album</c>.</summary>
        public virtual partial string Album
        {
            get => _album;
            set => _album = value;
        }

        private IReadOnlyList<object> _artwork = [];

        /// <summary><c>artwork</c>.</summary>
        public virtual partial IReadOnlyList<object> Artwork
        {
            get => _artwork;
            set => _artwork = value;
        }
    }
}

namespace RecursiveAI.OneWebRuntime.Device
{
    /// <summary><c>WakeLock</c> (Screen Wake Lock): the screen cannot be kept awake, so every request is refused.</summary>
    public partial class WakeLock
    {
        internal static WakeLock Make() => new();

        /// <summary><c>request(type)</c>: rejects with <c>NotAllowedError</c>.</summary>
        public virtual partial Task<WakeLockSentinel> Request(WakeLockType type) =>
            Refused.With<WakeLockSentinel>(new DomException("Wake lock permission request denied.", "NotAllowedError"));
    }
}

namespace RecursiveAI.OneWebRuntime.Html
{
    public partial class Navigator
    {
        private Media.MediaDevices? _mediaDevices;
        private Media.MediaSession? _mediaSession;
        private Device.WakeLock? _wakeLock;

        /// <summary><c>navigator.mediaDevices</c>.</summary>
        public virtual partial Media.MediaDevices MediaDevices => _mediaDevices ??= new Media.MediaDevices(Context);

        /// <summary><c>navigator.mediaSession</c>.</summary>
        public virtual partial Media.MediaSession MediaSession => _mediaSession ??= Media.MediaSession.Make();

        /// <summary><c>navigator.wakeLock</c>.</summary>
        public virtual partial Device.WakeLock WakeLock => _wakeLock ??= Device.WakeLock.Make();
    }
}
