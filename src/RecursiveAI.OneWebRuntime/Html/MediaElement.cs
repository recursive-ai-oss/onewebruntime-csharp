using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

// A media element with no media support (HTML §4.8.11): no resource is ever fetched or decoded, so it stays paused with nothing
// loaded, answers canPlayType with the empty string and rejects play() with NotSupportedError, which pages already handle for
// blocked autoplay and unsupported formats.
public partial class HTMLMediaElement
{
    private double _volume = 1;
    private bool? _muted;
    private double _playbackRate = 1;
    private double _defaultPlaybackRate = 1;
    private double _position;
    private bool _preservesPitch = true;
    private TextTrackList? _textTracks;
    private AudioTrackList? _audioTracks;
    private VideoTrackList? _videoTracks;

    /// <summary><c>error</c>: always null, no load is attempted.</summary>
    public virtual partial MediaError? Error => null;

    /// <summary><c>currentSrc</c>: the empty string, no resource is selected.</summary>
    public virtual partial string CurrentSrc => string.Empty;

    /// <summary><c>networkState</c>: <c>NETWORK_NO_SOURCE</c> (3) with a <c>src</c> attribute, else <c>NETWORK_EMPTY</c> (0).</summary>
    public virtual partial ushort NetworkState => HasAttribute("src") ? (ushort)3 : (ushort)0;

    /// <summary><c>readyState</c>: <c>HAVE_NOTHING</c>.</summary>
    public virtual partial ushort ReadyState => 0;

    /// <summary><c>seeking</c>: false.</summary>
    public virtual partial bool Seeking => false;

    /// <summary><c>ended</c>: false.</summary>
    public virtual partial bool Ended => false;

    /// <summary><c>paused</c>: true, playback never starts.</summary>
    public virtual partial bool Paused => true;

    /// <summary><c>duration</c>: NaN while there is no media.</summary>
    public virtual partial double Duration => double.NaN;

    /// <summary><c>buffered</c>: no ranges.</summary>
    public virtual partial TimeRanges Buffered => TimeRanges.Empty();

    /// <summary><c>played</c>: no ranges.</summary>
    public virtual partial TimeRanges Played => TimeRanges.Empty();

    /// <summary><c>seekable</c>: no ranges.</summary>
    public virtual partial TimeRanges Seekable => TimeRanges.Empty();

    /// <summary><c>currentTime</c>: without media, setting it stores the default playback start position, which reading returns.</summary>
    public virtual partial double CurrentTime { get => _position; set => _position = value; }

    /// <summary><c>volume</c>, 0 to 1.</summary>
    public virtual partial double Volume
    {
        get => _volume;
        set
        {
            if (!(value >= 0 && value <= 1))
            {
                throw WebErrors.Dom("The volume must be between 0 and 1.", "IndexSizeError");
            }
            if (value != _volume)
            {
                _volume = value;
                QueueMediaEvent("volumechange");
            }
        }
    }

    /// <summary><c>muted</c>: from the <c>muted</c> attribute until script sets it.</summary>
    public virtual partial bool Muted
    {
        get => _muted ?? HasAttribute("muted");
        set
        {
            if (value != Muted)
            {
                QueueMediaEvent("volumechange");
            }
            _muted = value;
        }
    }

    /// <summary><c>playbackRate</c>.</summary>
    public virtual partial double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            if (value != _playbackRate)
            {
                _playbackRate = value;
                QueueMediaEvent("ratechange");
            }
        }
    }

    /// <summary><c>defaultPlaybackRate</c>.</summary>
    public virtual partial double DefaultPlaybackRate
    {
        get => _defaultPlaybackRate;
        set
        {
            if (value != _defaultPlaybackRate)
            {
                _defaultPlaybackRate = value;
                QueueMediaEvent("ratechange");
            }
        }
    }

    /// <summary><c>preservesPitch</c>: stored.</summary>
    public virtual partial bool PreservesPitch { get => _preservesPitch; set => _preservesPitch = value; }

    /// <summary><c>textTracks</c>: empty.</summary>
    public virtual partial TextTrackList TextTracks => _textTracks ??= TextTrackList.Empty();

    /// <summary><c>audioTracks</c>: empty.</summary>
    public virtual partial AudioTrackList AudioTracks => _audioTracks ??= AudioTrackList.Empty();

    /// <summary><c>videoTracks</c>: empty.</summary>
    public virtual partial VideoTrackList VideoTracks => _videoTracks ??= VideoTrackList.Empty();

    /// <summary><c>canPlayType(type)</c>: the empty string, no format can be played.</summary>
    public virtual partial CanPlayTypeResult CanPlayType(string type) => CanPlayTypeResult.Empty;

    /// <summary><c>load()</c>: there is nothing to load.</summary>
    public virtual partial void Load()
    {
    }

    /// <summary><c>pause()</c>: already paused.</summary>
    public virtual partial void Pause()
    {
    }

    /// <summary><c>fastSeek(time)</c>: as setting <c>currentTime</c>.</summary>
    public virtual partial void FastSeek(double time) => _position = time;

    /// <summary><c>play()</c>: rejects with <c>NotSupportedError</c>.</summary>
    public virtual partial Task Play() =>
        Task.FromException(WebErrors.Dom("The element has no supported sources.", "NotSupportedError"));

    private void QueueMediaEvent(string type) => OwnerDocument!.QueueElementTask(() => Fire.Simple(this, type));
}

public partial class HTMLVideoElement
{
    /// <summary><c>videoWidth</c>: 0 while there is no media.</summary>
    public virtual partial uint VideoWidth => 0;

    /// <summary><c>videoHeight</c>: 0 while there is no media.</summary>
    public virtual partial uint VideoHeight => 0;
}

public partial class TimeRanges
{
    internal static TimeRanges Empty() => new();

    /// <summary>The number of ranges: 0.</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>start(index)</c>: there is no range to ask for.</summary>
    public virtual partial double Start(uint index) => throw WebErrors.Dom("The index is out of range.", "IndexSizeError");

    /// <summary><c>end(index)</c>: there is no range to ask for.</summary>
    public virtual partial double End(uint index) => throw WebErrors.Dom("The index is out of range.", "IndexSizeError");
}

public partial class TextTrackList
{
    internal static TextTrackList Empty() => new();

    /// <summary>The number of tracks: 0.</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>getTrackById(id)</c>: null.</summary>
    public virtual partial TextTrack? GetTrackById(string id) => null;

    /// <summary>The indexed getter: there are no tracks.</summary>
    public virtual partial TextTrack this[uint index] => null!;
}

public partial class AudioTrackList
{
    internal static AudioTrackList Empty() => new();

    /// <summary>The number of tracks: 0.</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>getTrackById(id)</c>: null.</summary>
    public virtual partial AudioTrack? GetTrackById(string id) => null;

    /// <summary>The indexed getter: there are no tracks.</summary>
    public virtual partial AudioTrack this[uint index] => null!;
}

public partial class VideoTrackList
{
    internal static VideoTrackList Empty() => new();

    /// <summary>The number of tracks: 0.</summary>
    public virtual partial uint Length => 0;

    /// <summary><c>selectedIndex</c>: -1.</summary>
    public virtual partial int SelectedIndex => -1;

    /// <summary><c>getTrackById(id)</c>: null.</summary>
    public virtual partial VideoTrack? GetTrackById(string id) => null;

    /// <summary>The indexed getter: there are no tracks.</summary>
    public virtual partial VideoTrack this[uint index] => null!;
}
