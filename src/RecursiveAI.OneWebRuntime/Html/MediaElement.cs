using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Media;

namespace RecursiveAI.OneWebRuntime.Html;

// The media element (HTML §4.8.11). With a host player (WebHost.Playback) the states and events come from it through MediaState. Without one
// there is no media support: nothing is fetched or decoded, canPlayType answers the empty string and play() rejects with NotSupportedError,
// which pages already handle for blocked autoplay and unsupported formats.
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

    internal MediaState? State { get; set; }

    private bool Supported => Ctx?.Media is not null;

    /// <summary><c>error</c>: the fatal error of the current resource, or null.</summary>
    public virtual partial MediaError? Error => State?.Error;

    /// <summary><c>currentSrc</c>: the address of the selected resource, or the empty string.</summary>
    public virtual partial string CurrentSrc => State?.CurrentSrc ?? string.Empty;

    /// <summary><c>networkState</c>. Without a player: <c>NETWORK_NO_SOURCE</c> (3) with a <c>src</c> attribute, else <c>NETWORK_EMPTY</c> (0).</summary>
    public virtual partial ushort NetworkState =>
        State is { } state ? state.NetworkState : !Supported && HasAttribute("src") ? (ushort)3 : (ushort)0;

    /// <summary><c>readyState</c>.</summary>
    public virtual partial ushort ReadyState => State?.ReadyState ?? 0;

    /// <summary><c>seeking</c>.</summary>
    public virtual partial bool Seeking => State is { Opened: true, Player: { } p } && p.Seeking;

    /// <summary><c>ended</c>.</summary>
    public virtual partial bool Ended => State is { Opened: true, Player: { } p } && p.Ended;

    /// <summary><c>paused</c>.</summary>
    public virtual partial bool Paused => State?.Player is not { } p || p.Paused;

    /// <summary><c>duration</c>: NaN while unknown.</summary>
    public virtual partial double Duration => State is { Opened: true, Player: { } p } ? p.Duration : double.NaN;

    /// <summary><c>buffered</c>.</summary>
    public virtual partial TimeRanges Buffered => State is { Opened: true, Player: { } p } ? TimeRanges.Of(p.Buffered) : TimeRanges.Empty();

    /// <summary><c>played</c>.</summary>
    public virtual partial TimeRanges Played => State is { Opened: true, Player: { } p } ? TimeRanges.Of(p.Played) : TimeRanges.Empty();

    /// <summary><c>seekable</c>.</summary>
    public virtual partial TimeRanges Seekable => State is { Opened: true, Player: { } p } ? TimeRanges.Of(p.Seekable) : TimeRanges.Empty();

    /// <summary><c>currentTime</c>: before metadata, setting it stores the default playback start position, which reading returns.</summary>
    public virtual partial double CurrentTime
    {
        get => State is { } state ? state.CurrentTime : _position;
        set
        {
            _position = value;
            State?.Seek(value);
        }
    }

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
                ApplyOrQueue(player => player.Volume = value, "volumechange");
            }
        }
    }

    /// <summary><c>muted</c>: from the <c>muted</c> attribute until script sets it.</summary>
    public virtual partial bool Muted
    {
        get => _muted ?? HasAttribute("muted");
        set
        {
            bool changed = value != Muted;
            _muted = value;
            if (changed)
            {
                ApplyOrQueue(player => player.Muted = value, "volumechange");
            }
        }
    }

    /// <summary><c>playbackRate</c>.</summary>
    public virtual partial double PlaybackRate
    {
        get => State?.Player?.PlaybackRate ?? _playbackRate;
        set
        {
            CheckRate(value);
            if (value != PlaybackRate)
            {
                _playbackRate = value;
                ApplyOrQueue(player => player.PlaybackRate = value, "ratechange");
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
                ApplyOrQueue(player => player.DefaultPlaybackRate = value, "ratechange");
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

    /// <summary><c>canPlayType(type)</c>.</summary>
    public virtual partial CanPlayTypeResult CanPlayType(string type) =>
        Ctx?.Media is { } media && CanPlayTypeResultExtensions.TryParse(media.Playback.CanPlayType(type), out CanPlayTypeResult result) ? result : CanPlayTypeResult.Empty;

    /// <summary><c>load()</c>: the load algorithm.</summary>
    public virtual partial void Load()
    {
        _position = 0;
        Ctx?.Media?.Load(this);
    }

    /// <summary><c>pause()</c>.</summary>
    public virtual partial void Pause() => Ctx?.Media?.Pause(this);

    /// <summary><c>fastSeek(time)</c>.</summary>
    public virtual partial void FastSeek(double time)
    {
        _position = time;
        State?.Seek(time, fast: true);
    }

    /// <summary><c>play()</c>.</summary>
    public virtual partial Task Play() =>
        Ctx?.Media is { } media
            ? media.Play(this)
            : Task.FromException(WebErrors.Dom("The element has no supported sources.", "NotSupportedError"));

    internal double DefaultStartPosition
    {
        get => _position;
        set => _position = value;
    }

    private static void CheckRate(double value)
    {
        if (value != 0 && !(value >= 0.0625 && value <= 16))
        {
            throw WebErrors.Dom("The playback rate is not supported.", "NotSupportedError");
        }
    }

    // A player raises the change event itself; without one the element does.
    private void ApplyOrQueue(Action<IMediaPlayer> apply, string type)
    {
        if (State is { Player: { } player } state)
        {
            apply(player);
            state.Host.Pump();
        }
        else
        {
            OwnerDocument!.QueueElementTask(() => Fire.Simple(this, type));
        }
    }
}

public partial class HTMLVideoElement
{
    /// <summary><c>videoWidth</c>: 0 while there is no media.</summary>
    public virtual partial uint VideoWidth => State is { Opened: true, Player: { } p } ? (uint)p.VideoWidth : 0;

    /// <summary><c>videoHeight</c>: 0 while there is no media.</summary>
    public virtual partial uint VideoHeight => State is { Opened: true, Player: { } p } ? (uint)p.VideoHeight : 0;

    // The current frame as canvas pixels (the caller owns the surface); null before there is one (HTML §4.12.5.1.14 "check the usability").
    internal ICanvasSurface? FrameSurface(ICanvasHost host, out bool originClean)
    {
        originClean = true;
        if (State is not { Opened: true, Player: { ReadyState: >= 2 } player } state || !player.TryGetFrame(out MediaFrame frame))
        {
            return null;
        }

        ICanvasSurface? surface = host.CreateSurface(frame.Width, frame.Height);
        if (surface is null)
        {
            return null;
        }

        byte[] rgba = new byte[checked(frame.Width * frame.Height * 4)];
        frame.CopyRgba(rgba);
        surface.PutPixels(0, 0, frame.Width, frame.Height, rgba);
        originClean = state.OriginClean;
        return surface;
    }

    /// <summary><c>getVideoPlaybackQuality()</c>.</summary>
    public virtual partial VideoPlaybackQuality GetVideoPlaybackQuality()
    {
        var counts = State is { Opened: true, Player: { } p } ? p.FrameCounts : default;
        return VideoPlaybackQuality.Create(Ctx?.Scripting?.Environment.HighResNow() ?? 0, counts);
    }
}

public partial class MediaError
{
    private ushort _code;
    private string _message = string.Empty;

    internal static MediaError Create(ushort code, string message) => new() { _code = code, _message = message };

    /// <summary><c>code</c>: one of the <c>MEDIA_ERR_*</c> constants.</summary>
    public virtual partial ushort Code => _code;

    /// <summary><c>message</c>.</summary>
    public virtual partial string Message => _message;
}

public partial class TimeRanges
{
    private IReadOnlyList<MediaRange> _ranges = [];

    internal static TimeRanges Empty() => new();

    internal static TimeRanges Of(IReadOnlyList<MediaRange> ranges) => new() { _ranges = [.. ranges] };

    /// <summary>The number of ranges.</summary>
    public virtual partial uint Length => (uint)_ranges.Count;

    /// <summary><c>start(index)</c>.</summary>
    public virtual partial double Start(uint index) => At(index).Start;

    /// <summary><c>end(index)</c>.</summary>
    public virtual partial double End(uint index) => At(index).End;

    private MediaRange At(uint index) =>
        index < _ranges.Count ? _ranges[(int)index] : throw WebErrors.Dom("The index is out of range.", "IndexSizeError");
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
