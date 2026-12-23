using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Oracle.Sites;

/// <summary>
/// A media player that decodes nothing. The reference browser has codecs, so its videos take their natural size and <c>play()</c> succeeds;
/// without a player ours reject with NotSupportedError and keep the default shape. This one reads the size and duration from an MP4's movie
/// header (ISO/IEC 14496-12) and follows play and pause without moving the position. Anything else stays unloaded, without an error.
/// </summary>
internal sealed class StandInPlayback : IMediaPlayback
{
    public IMediaPlayer CreatePlayer(IClock clock) => new Player();

    public IMediaSourceBackend CreateMediaSource() => new Source();

    public string CanPlayType(string type)
    {
        string essence = type.Split(';')[0].Trim();
        bool known = essence is "video/mp4" or "video/webm" or "video/ogg" or "audio/mp4" or "audio/mpeg" or "audio/webm" or "audio/ogg" or "audio/wav";
        return !known ? "" : type.Contains("codecs", StringComparison.OrdinalIgnoreCase) ? "probably" : "maybe";
    }

    public bool IsTypeSupported(string type) => false;

    public MediaDecodingSupport DecodingInfo(MediaDecodingQuery query) => default;

    private sealed class Player : IMediaPlayer
    {
        private readonly Queue<string> _events = new();

        public event Action<string>? Event;

        public int ReadyState { get; private set; }
        public int NetworkState { get; private set; }
        public bool Paused { get; private set; } = true;
        public bool Seeking => false;
        public bool Ended => false;
        public int ErrorCode => 0;
        public string ErrorMessage => "";
        public double CurrentTime { get; set; }
        public double Duration { get; private set; } = double.NaN;
        public double PlaybackRate { get; set; } = 1;
        public double DefaultPlaybackRate { get; set; } = 1;
        public double Volume { get; set; } = 1;
        public bool Muted { get; set; }
        public bool Loop { get; set; }
        public int VideoWidth { get; private set; }
        public int VideoHeight { get; private set; }
        public IReadOnlyList<MediaRange> Buffered => Seekable;
        public IReadOnlyList<MediaRange> Seekable => ReadyState > 0 ? [new(0, Duration)] : [];
        public IReadOnlyList<MediaRange> Played => [];
        public (long Total, long Dropped, long Corrupted) FrameCounts => default;

        public void Open(Stream stream)
        {
            using MemoryStream bytes = new();
            stream.CopyTo(bytes);
            ReadBoxes(bytes.GetBuffer().AsSpan(0, (int)bytes.Length), 0);
            NetworkState = 1;
            if (double.IsNaN(Duration))
            {
                return;
            }

            ReadyState = 4;
            foreach (string name in (string[])["durationchange", "resize", "loadedmetadata", "loadeddata", "canplay", "canplaythrough"])
            {
                _events.Enqueue(name);
            }

            if (!Paused)
            {
                _events.Enqueue("playing");
            }
        }

        // The movie header gives the duration, each track header its presentation size as the last two 16.16 fields.
        private void ReadBoxes(ReadOnlySpan<byte> data, int depth)
        {
            while (data.Length >= 8 && depth < 4)
            {
                uint size = BinaryPrimitives.ReadUInt32BigEndian(data);
                if (size < 8 || size > data.Length)
                {
                    return;
                }

                ReadOnlySpan<byte> type = data.Slice(4, 4), body = data[8..(int)size];
                if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8))
                {
                    ReadBoxes(body, depth + 1);
                }
                else if (type.SequenceEqual("mvhd"u8) && body.Length >= 32)
                {
                    bool wide = body[0] == 1;
                    uint scale = BinaryPrimitives.ReadUInt32BigEndian(body[(wide ? 20 : 12)..]);
                    ulong duration = wide ? BinaryPrimitives.ReadUInt64BigEndian(body[24..]) : BinaryPrimitives.ReadUInt32BigEndian(body[16..]);
                    if (scale > 0)
                    {
                        Duration = (double)duration / scale;
                    }
                }
                else if (type.SequenceEqual("tkhd"u8) && body.Length >= 8)
                {
                    int width = BinaryPrimitives.ReadUInt16BigEndian(body[^8..]), height = BinaryPrimitives.ReadUInt16BigEndian(body[^4..]);
                    if ((long)width * height > (long)VideoWidth * VideoHeight)
                    {
                        (VideoWidth, VideoHeight) = (width, height);
                    }
                }

                data = data[(int)size..];
            }
        }

        public void Open(IMediaSourceBackend source)
        {
        }

        public void Close() => _events.Clear();

        public void Dispose() => _events.Clear();

        public void Play()
        {
            if (Paused)
            {
                Paused = false;
                _events.Enqueue("play");
                if (ReadyState > 0)
                {
                    _events.Enqueue("playing");
                }
            }
        }

        public void Pause()
        {
            if (!Paused)
            {
                Paused = true;
                _events.Enqueue("pause");
            }
        }

        public void FastSeek(double time) => CurrentTime = time;

        public void Update()
        {
            while (_events.TryDequeue(out string? name))
            {
                Event?.Invoke(name);
            }
        }

        // A black picture of the video's size: what a layout takes its natural size from.
        public bool TryGetFrame(out MediaFrame frame)
        {
            frame = new Black(VideoWidth, VideoHeight);
            return ReadyState >= 2 && VideoWidth > 0 && VideoHeight > 0;
        }
    }

    private sealed class Black(int width, int height) : MediaFrame
    {
        public override long Id => 1;
        public override int Width => width;
        public override int Height => height;
        public override void CopyRgba(Span<byte> rgba) => rgba.Clear();
    }

    // Media Source Extensions say they support no type, so a source never opens.
    private sealed class Source : IMediaSourceBackend
    {
        public event Action<string>? Event { add { } remove { } }
        public event Action<bool, string>? ListEvent { add { } remove { } }
        public event Action? TaskQueued { add { } remove { } }
        public string ReadyState => "closed";
        public double Duration { get; set; } = double.NaN;
        public IReadOnlyList<ISourceBufferBackend> SourceBuffers => [];
        public IReadOnlyList<ISourceBufferBackend> ActiveSourceBuffers => [];
        public ISourceBufferBackend AddSourceBuffer(string type) => throw new NotSupportedException("No media source types are supported.");
        public void RemoveSourceBuffer(ISourceBufferBackend buffer) { }
        public void EndOfStream(string? error) { }
        public void SetLiveSeekableRange(double start, double end) { }
        public void ClearLiveSeekableRange() { }
        public void Dispose() { }
    }
}
