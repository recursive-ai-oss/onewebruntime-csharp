using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Media;

// Media Source Extensions over the host's media source (IMediaSourceBackend), which holds the state and raises the events.
public partial class MediaSource
{
    private readonly Dictionary<ISourceBufferBackend, SourceBuffer> _buffers = new();
    private SourceBufferList? _list;
    private SourceBufferList? _active;
    private MediaState? _element;

    internal IMediaSourceBackend? Backend { get; private set; }

    private static IMediaPlayback? Playback => WebContext.Current.Seams?.Playback;

    private partial void Construct()
    {
        Backend = Playback?.CreateMediaSource();
        if (Backend is { } backend)
        {
            backend.Event += type => Fire.Simple(this, type);
            backend.ListEvent += (active, type) => Fire.Simple(active ? ActiveSourceBuffers : SourceBuffers, type);
            backend.TaskQueued += () => _element?.Host.Touch(_element);
        }
    }

    internal void Attach(MediaState element) => _element = element;

    /// <summary><c>MediaSource.isTypeSupported(type)</c>.</summary>
    public static partial bool IsTypeSupported(string type) => type.Length > 0 && Playback?.IsTypeSupported(type) == true;

    /// <summary><c>canConstructInDedicatedWorker</c>: false, a media source belongs to a window here.</summary>
    public static partial bool CanConstructInDedicatedWorker => false;

    /// <summary><c>sourceBuffers</c>.</summary>
    public virtual partial SourceBufferList SourceBuffers => _list ??= SourceBufferList.Create(this, active: false);

    /// <summary><c>activeSourceBuffers</c>.</summary>
    public virtual partial SourceBufferList ActiveSourceBuffers => _active ??= SourceBufferList.Create(this, active: true);

    /// <summary><c>readyState</c>.</summary>
    public virtual partial ReadyState ReadyState => Backend?.ReadyState switch
    {
        "open" => ReadyState.Open,
        "ended" => ReadyState.Ended,
        _ => ReadyState.Closed,
    };

    /// <summary><c>duration</c>.</summary>
    public virtual partial double Duration
    {
        get => Backend?.Duration ?? double.NaN;
        set => Run(backend => backend.Duration = value);
    }

    /// <summary><c>addSourceBuffer(type)</c>.</summary>
    public virtual partial SourceBuffer AddSourceBuffer(string type)
    {
        ISourceBufferBackend? added = null;
        Run(backend => added = backend.AddSourceBuffer(type));
        return Wrap(added!);
    }

    /// <summary><c>removeSourceBuffer(sourceBuffer)</c>.</summary>
    public virtual partial void RemoveSourceBuffer(SourceBuffer sourceBuffer)
    {
        if (sourceBuffer.Source != this)
        {
            throw WebErrors.Dom("The SourceBuffer belongs to another MediaSource.", "NotFoundError");
        }

        Run(backend => backend.RemoveSourceBuffer(sourceBuffer.Backend));
    }

    /// <summary><c>endOfStream(error)</c>.</summary>
    public virtual partial void EndOfStream(EndOfStreamError? error) => Run(backend => backend.EndOfStream(error?.ToIdlString()));

    /// <summary><c>setLiveSeekableRange(start, end)</c>.</summary>
    public virtual partial void SetLiveSeekableRange(double start, double end) => Run(backend => backend.SetLiveSeekableRange(start, end));

    /// <summary><c>clearLiveSeekableRange()</c>.</summary>
    public virtual partial void ClearLiveSeekableRange() => Run(backend => backend.ClearLiveSeekableRange());

    internal SourceBuffer Wrap(ISourceBufferBackend backend)
    {
        if (!_buffers.TryGetValue(backend, out SourceBuffer? buffer))
        {
            _buffers[backend] = buffer = SourceBuffer.Create(this, backend);
        }

        return buffer;
    }

    // A call into the host, with its errors as script errors; the element then has something to do.
    internal void Run(Action<IMediaSourceBackend> call)
    {
        if (Backend is not { } backend)
        {
            throw WebErrors.Dom("The MediaSource is not open.", "InvalidStateError");
        }

        try
        {
            call(backend);
        }
        catch (MediaSourceException e)
        {
            throw e.Name == "TypeError" ? WebErrors.TypeError(e.Message) : WebErrors.Dom(e.Message, e.Name);
        }

        _element?.Host.Touch(_element);
    }
}

public partial class SourceBuffer
{
    private AudioTrackList? _audioTracks;
    private VideoTrackList? _videoTracks;
    private TextTrackList? _textTracks;

    internal MediaSource Source { get; private set; } = null!;

    internal ISourceBufferBackend Backend { get; private set; } = null!;

    internal static SourceBuffer Create(MediaSource source, ISourceBufferBackend backend)
    {
        var buffer = new SourceBuffer { Source = source, Backend = backend };
        backend.Event += type => Fire.Simple(buffer, type);
        return buffer;
    }

    /// <summary><c>mode</c>.</summary>
    public virtual partial AppendMode Mode
    {
        get => Backend.Mode == "sequence" ? AppendMode.Sequence : AppendMode.Segments;
        set => Source.Run(_ => Backend.Mode = value.ToIdlString());
    }

    /// <summary><c>updating</c>.</summary>
    public virtual partial bool Updating => Backend.Updating;

    /// <summary><c>buffered</c>.</summary>
    public virtual partial TimeRanges Buffered
    {
        get
        {
            IReadOnlyList<MediaRange> ranges = [];
            Source.Run(_ => ranges = Backend.Buffered);
            return TimeRanges.Of(ranges);
        }
    }

    /// <summary><c>timestampOffset</c>.</summary>
    public virtual partial double TimestampOffset
    {
        get => Backend.TimestampOffset;
        set => Source.Run(_ => Backend.TimestampOffset = value);
    }

    /// <summary><c>appendWindowStart</c>.</summary>
    public virtual partial double AppendWindowStart
    {
        get => Backend.AppendWindowStart;
        set => Source.Run(_ => Backend.AppendWindowStart = value);
    }

    /// <summary><c>appendWindowEnd</c>.</summary>
    public virtual partial double AppendWindowEnd
    {
        get => Backend.AppendWindowEnd;
        set => Source.Run(_ => Backend.AppendWindowEnd = value);
    }

    /// <summary><c>audioTracks</c>: empty.</summary>
    public virtual partial AudioTrackList AudioTracks => _audioTracks ??= AudioTrackList.Empty();

    /// <summary><c>videoTracks</c>: empty.</summary>
    public virtual partial VideoTrackList VideoTracks => _videoTracks ??= VideoTrackList.Empty();

    /// <summary><c>textTracks</c>: empty.</summary>
    public virtual partial TextTrackList TextTracks => _textTracks ??= TextTrackList.Empty();

    /// <summary><c>appendBuffer(data)</c>.</summary>
    public virtual partial void AppendBuffer(object data)
    {
        ReadOnlyMemory<byte> bytes = data switch
        {
            Streams.ByteView view => view.Memory,
            byte[] array => array,
            ReadOnlyMemory<byte> memory => memory,
            Memory<byte> memory => memory,
            _ => throw WebErrors.TypeError("appendBuffer takes a BufferSource."),
        };
        Source.Run(_ => Backend.AppendBuffer(bytes.Span));
    }

    /// <summary><c>abort()</c>.</summary>
    public virtual partial void Abort() => Source.Run(_ => Backend.Abort());

    /// <summary><c>changeType(type)</c>.</summary>
    public virtual partial void ChangeType(string type) => Source.Run(_ => Backend.ChangeType(type));

    /// <summary><c>remove(start, end)</c>.</summary>
    public virtual partial void Remove(double start, double end) => Source.Run(_ => Backend.Remove(start, end));
}

public partial class SourceBufferList
{
    private MediaSource _source = null!;
    private bool _activeOnly;

    internal static SourceBufferList Create(MediaSource source, bool active) => new() { _source = source, _activeOnly = active };

    private IReadOnlyList<ISourceBufferBackend> Items =>
        _source.Backend is { } backend ? _activeOnly ? backend.ActiveSourceBuffers : backend.SourceBuffers : [];

    /// <summary>The number of buffers.</summary>
    public virtual partial uint Length => (uint)Items.Count;

    /// <summary>The indexed getter.</summary>
    public virtual partial SourceBuffer this[uint index] => index < Items.Count ? _source.Wrap(Items[(int)index]) : null!;
}

public partial class VideoPlaybackQuality
{
    private double _creationTime;
    private (long Total, long Dropped, long Corrupted) _counts;

    internal static VideoPlaybackQuality Create(double time, (long Total, long Dropped, long Corrupted) counts) =>
        new() { _creationTime = time, _counts = counts };

    /// <summary><c>creationTime</c>.</summary>
    public virtual partial double CreationTime => _creationTime;

    /// <summary><c>droppedVideoFrames</c>.</summary>
    public virtual partial uint DroppedVideoFrames => (uint)_counts.Dropped;

    /// <summary><c>totalVideoFrames</c>.</summary>
    public virtual partial uint TotalVideoFrames => (uint)_counts.Total;

    /// <summary><c>corruptedVideoFrames</c>.</summary>
    public virtual partial uint CorruptedVideoFrames => (uint)_counts.Corrupted;
}

public partial class MediaCapabilities
{
    internal static MediaCapabilities Create() => new();

    /// <summary><c>decodingInfo(configuration)</c>.</summary>
    public virtual partial Task<MediaCapabilitiesDecodingInfo> DecodingInfo(MediaDecodingConfiguration configuration)
    {
        if (configuration.Video is null && configuration.Audio is null)
        {
            return Task.FromException<MediaCapabilitiesDecodingInfo>(WebErrors.TypeError("The configuration has neither video nor audio."));
        }

        VideoDecodingQuery? video = configuration.Video is { } v
            ? new(v.ContentType, (int)Math.Min(v.Width, int.MaxValue), (int)Math.Min(v.Height, int.MaxValue), (long)Math.Min(v.Bitrate, long.MaxValue), v.Framerate)
            : null;
        AudioDecodingQuery? audio = configuration.Audio is { } a
            ? new(a.ContentType, int.TryParse(a.Channels, System.Globalization.CultureInfo.InvariantCulture, out int channels) ? channels : 0, (long)Math.Min(a.Bitrate ?? 0, long.MaxValue), (int)Math.Min(a.Samplerate ?? 0, int.MaxValue))
            : null;
        MediaDecodingSupport support = configuration.Type != MediaDecodingType.Webrtc && configuration.KeySystemConfiguration is null
            && WebContext.Current.Seams?.Playback is { } playback
                ? playback.DecodingInfo(new(configuration.Type == MediaDecodingType.MediaSource, video, audio))
                : default;
        return Task.FromResult(new MediaCapabilitiesDecodingInfo
        {
            Supported = support.Supported,
            Smooth = support.Smooth,
            PowerEfficient = support.PowerEfficient,
            Configuration = configuration,
        });
    }

    /// <summary><c>encodingInfo(configuration)</c>: nothing can be encoded.</summary>
    public virtual partial Task<MediaCapabilitiesEncodingInfo> EncodingInfo(MediaEncodingConfiguration configuration) =>
        Task.FromResult(new MediaCapabilitiesEncodingInfo { Supported = false, Smooth = false, PowerEfficient = false, Configuration = configuration });
}
