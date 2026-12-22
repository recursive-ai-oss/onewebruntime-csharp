using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// The host's media player, behind <c>video</c>, <c>audio</c> and Media Source Extensions. The library implements the web API and the fetching; the
/// host's player demultiplexes, decodes, keeps time and plays sound. A host that supplies none (<see cref="WebHost.Playback"/> null) is a browser
/// that can play no format.
/// </summary>
/// <remarks>All members, and everything they return, are used on the event-loop thread only.</remarks>
public interface IMediaPlayback
{
    /// <summary>Creates a player with nothing open.</summary>
    /// <param name="clock">The document's clock: the player keeps time by it where no audio device does.</param>
    IMediaPlayer CreatePlayer(IClock clock);

    /// <summary>Creates a media source that <see cref="IMediaPlayer.Open(IMediaSourceBackend)"/> of this host's players accepts.</summary>
    IMediaSourceBackend CreateMediaSource();

    /// <summary><c>canPlayType</c>: <c>""</c>, <c>"maybe"</c> or <c>"probably"</c>.</summary>
    /// <param name="type">A MIME type, possibly with a <c>codecs</c> parameter.</param>
    string CanPlayType(string type);

    /// <summary><c>MediaSource.isTypeSupported</c>.</summary>
    /// <param name="type">A MIME type with its codecs.</param>
    bool IsTypeSupported(string type);

    /// <summary>Media Capabilities <c>decodingInfo</c>.</summary>
    /// <param name="query">The configuration asked about.</param>
    MediaDecodingSupport DecodingInfo(MediaDecodingQuery query);

    /// <summary>Whether media with sound may start without a user gesture. Muted media may always start.</summary>
    bool AllowsAutoplayWithSound => false;
}

/// <summary>
/// One player, with the states and events of the HTML media element (HTML §4.8.11). Times are in seconds. <see cref="Update"/> moves playback on and
/// raises <see cref="Event"/>; nothing changes state behind the caller's back.
/// </summary>
public interface IMediaPlayer : IDisposable
{
    /// <summary>A media element event, by its DOM name, raised from <see cref="Update"/>.</summary>
    event Action<string>? Event;

    /// <summary><c>readyState</c>, 0 to 4.</summary>
    int ReadyState { get; }

    /// <summary><c>networkState</c>, 0 to 3.</summary>
    int NetworkState { get; }

    /// <summary><c>paused</c>.</summary>
    bool Paused { get; }

    /// <summary><c>seeking</c>.</summary>
    bool Seeking { get; }

    /// <summary><c>ended</c>.</summary>
    bool Ended { get; }

    /// <summary>The <c>MediaError</c> code of the fatal error, or 0.</summary>
    int ErrorCode { get; }

    /// <summary>The message of the fatal error, or the empty string.</summary>
    string ErrorMessage { get; }

    /// <summary>The playback position. Setting it seeks exactly.</summary>
    double CurrentTime { get; set; }

    /// <summary>The duration; NaN while unknown.</summary>
    double Duration { get; }

    /// <summary><c>playbackRate</c>.</summary>
    double PlaybackRate { get; set; }

    /// <summary><c>defaultPlaybackRate</c>.</summary>
    double DefaultPlaybackRate { get; set; }

    /// <summary>Loudness from 0 to 1.</summary>
    double Volume { get; set; }

    /// <summary><c>muted</c>.</summary>
    bool Muted { get; set; }

    /// <summary><c>loop</c>.</summary>
    bool Loop { get; set; }

    /// <summary><c>videoWidth</c>.</summary>
    int VideoWidth { get; }

    /// <summary><c>videoHeight</c>.</summary>
    int VideoHeight { get; }

    /// <summary><c>buffered</c>.</summary>
    IReadOnlyList<MediaRange> Buffered { get; }

    /// <summary><c>seekable</c>.</summary>
    IReadOnlyList<MediaRange> Seekable { get; }

    /// <summary><c>played</c>.</summary>
    IReadOnlyList<MediaRange> Played { get; }

    /// <summary>Frames decoded and dropped since the source was opened.</summary>
    (long Total, long Dropped, long Corrupted) FrameCounts { get; }

    /// <summary>Opens a resource: whole in memory, or a stream that reads by ranges (see <see cref="CanStream"/>). Bytes that are no playable media end in an <c>error</c> event and a non-zero <see cref="ErrorCode"/>, not an exception.</summary>
    /// <param name="stream">A seekable stream, which the player owns from here on.</param>
    void Open(Stream stream);

    /// <summary>
    /// Whether <see cref="Open(Stream)"/> may be given a stream that fetches the resource by byte ranges as it is read. Such a player reads it
    /// from threads of its own after opening: a read blocks until the bytes are there, and throws <see cref="IOException"/> if it is made on
    /// the event loop's thread and they are not. False, the default, gets the whole resource.
    /// </summary>
    bool CanStream => false;

    /// <summary>
    /// Called before <see cref="Open(Stream)"/> with a stream that fetches by ranges. Reads, on other threads than the calling one, everything
    /// <see cref="Open(Stream)"/> will read, without changing this player.
    /// </summary>
    /// <param name="stream">The stream that <see cref="Open(Stream)"/> will be given.</param>
    /// <param name="cancellationToken">The load was given up.</param>
    Task PrepareAsync(Stream stream, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Attaches a media source made by <see cref="IMediaPlayback.CreateMediaSource"/>.</summary>
    void Open(IMediaSourceBackend source);

    /// <summary>Empties the player (the element's load algorithm).</summary>
    void Close();

    /// <summary><c>play()</c>, without the promise. With nothing open it stands for the source opened next.</summary>
    void Play();

    /// <summary><c>pause()</c>.</summary>
    void Pause();

    /// <summary><c>fastSeek()</c>.</summary>
    /// <param name="time">The position in seconds.</param>
    void FastSeek(double time);

    /// <summary>Moves playback on and raises the pending events.</summary>
    void Update();

    /// <summary>The frame at the current position.</summary>
    /// <param name="frame">The frame, valid until the next call into the player.</param>
    /// <returns>False when there is no picture.</returns>
    bool TryGetFrame(out MediaFrame frame);
}

/// <summary>A decoded picture.</summary>
public abstract class MediaFrame
{
    /// <summary>Differs between frames of one player, so a consumer can tell whether the picture changed.</summary>
    public abstract long Id { get; }

    /// <summary>Width in square pixels.</summary>
    public abstract int Width { get; }

    /// <summary>Height in square pixels.</summary>
    public abstract int Height { get; }

    /// <summary>Writes the pixels as straight-alpha sRGB RGBA, top row first.</summary>
    /// <param name="rgba">At least <c>Width * Height * 4</c> bytes.</param>
    public abstract void CopyRgba(Span<byte> rgba);
}

/// <summary>A stretch of media time in seconds.</summary>
/// <param name="Start">First instant.</param>
/// <param name="End">End instant.</param>
public readonly record struct MediaRange(double Start, double End);

/// <summary>The host's half of a <c>MediaSource</c>, with the names and semantics of Media Source Extensions.</summary>
public interface IMediaSourceBackend : IDisposable
{
    /// <summary><c>sourceopen</c>, <c>sourceended</c> or <c>sourceclose</c>.</summary>
    event Action<string>? Event;

    /// <summary>A buffer joined (<c>addsourcebuffer</c>) or left (<c>removesourcebuffer</c>) a list; the flag says whether it is <c>activeSourceBuffers</c>.</summary>
    event Action<bool, string>? ListEvent;

    /// <summary>Events are waiting to be raised: call the attached player's <see cref="IMediaPlayer.Update"/> soon.</summary>
    event Action? TaskQueued;

    /// <summary><c>readyState</c>: <c>closed</c>, <c>open</c> or <c>ended</c>.</summary>
    string ReadyState { get; }

    /// <summary><c>duration</c>; NaN while closed.</summary>
    double Duration { get; set; }

    /// <summary><c>sourceBuffers</c>.</summary>
    IReadOnlyList<ISourceBufferBackend> SourceBuffers { get; }

    /// <summary><c>activeSourceBuffers</c>.</summary>
    IReadOnlyList<ISourceBufferBackend> ActiveSourceBuffers { get; }

    /// <summary><c>addSourceBuffer(type)</c>.</summary>
    ISourceBufferBackend AddSourceBuffer(string type);

    /// <summary><c>removeSourceBuffer(buffer)</c>.</summary>
    void RemoveSourceBuffer(ISourceBufferBackend buffer);

    /// <summary><c>endOfStream(error)</c>: null, <c>network</c> or <c>decode</c>.</summary>
    void EndOfStream(string? error);

    /// <summary><c>setLiveSeekableRange</c>.</summary>
    void SetLiveSeekableRange(double start, double end);

    /// <summary><c>clearLiveSeekableRange</c>.</summary>
    void ClearLiveSeekableRange();
}

/// <summary>The host's half of a <c>SourceBuffer</c>.</summary>
public interface ISourceBufferBackend
{
    /// <summary><c>updatestart</c>, <c>update</c>, <c>updateend</c>, <c>error</c> or <c>abort</c>.</summary>
    event Action<string>? Event;

    /// <summary><c>mode</c>: <c>segments</c> or <c>sequence</c>.</summary>
    string Mode { get; set; }

    /// <summary><c>updating</c>.</summary>
    bool Updating { get; }

    /// <summary><c>timestampOffset</c>.</summary>
    double TimestampOffset { get; set; }

    /// <summary><c>appendWindowStart</c>.</summary>
    double AppendWindowStart { get; set; }

    /// <summary><c>appendWindowEnd</c>.</summary>
    double AppendWindowEnd { get; set; }

    /// <summary><c>buffered</c>.</summary>
    IReadOnlyList<MediaRange> Buffered { get; }

    /// <summary><c>appendBuffer(data)</c>; the bytes are copied before it returns.</summary>
    void AppendBuffer(ReadOnlySpan<byte> data);

    /// <summary><c>abort()</c>.</summary>
    void Abort();

    /// <summary><c>changeType(type)</c>.</summary>
    void ChangeType(string type);

    /// <summary><c>remove(start, end)</c>.</summary>
    void Remove(double start, double end);
}

/// <summary>What a media source or source buffer throws: <see cref="Name"/> is the JavaScript error name (<c>TypeError</c> or a <c>DOMException</c> name).</summary>
public sealed class MediaSourceException : Exception
{
    /// <summary>Creates the error.</summary>
    /// <param name="name">The JavaScript error name.</param>
    /// <param name="message">What happened.</param>
    public MediaSourceException(string name, string message)
        : base(message) => Name = name;

    /// <summary>The JavaScript error name.</summary>
    public string Name { get; }

    /// <summary>Creates an <c>InvalidStateError</c>.</summary>
    public MediaSourceException()
        : this("InvalidStateError", "The media source is not in a state that allows this.")
    {
    }

    /// <summary>Creates an <c>InvalidStateError</c> with a message.</summary>
    public MediaSourceException(string message)
        : this("InvalidStateError", message)
    {
    }

    /// <summary>Creates an <c>InvalidStateError</c> with a message and cause.</summary>
    public MediaSourceException(string message, Exception innerException)
        : base(message, innerException) => Name = "InvalidStateError";
}

/// <summary>A Media Capabilities question.</summary>
/// <param name="MediaSource">Whether the type is <c>media-source</c> rather than <c>file</c>.</param>
/// <param name="Video">The video half, or null.</param>
/// <param name="Audio">The audio half, or null.</param>
public sealed record MediaDecodingQuery(bool MediaSource, VideoDecodingQuery? Video, AudioDecodingQuery? Audio);

/// <summary>The video half of a <see cref="MediaDecodingQuery"/>.</summary>
public sealed record VideoDecodingQuery(string ContentType, int Width, int Height, long Bitrate, double Framerate);

/// <summary>The audio half of a <see cref="MediaDecodingQuery"/>.</summary>
public sealed record AudioDecodingQuery(string ContentType, int Channels, long Bitrate, int SampleRate);

/// <summary>The answer to a <see cref="MediaDecodingQuery"/>.</summary>
public readonly record struct MediaDecodingSupport(bool Supported, bool Smooth, bool PowerEfficient);
