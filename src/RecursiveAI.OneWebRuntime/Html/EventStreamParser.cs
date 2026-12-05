using System;
using System.Buffers;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>One event the event-stream parser dispatches (HTML §9.2.6 "dispatch the event").</summary>
/// <param name="Type">The event name: the last <c>event</c> field, or <c>message</c>.</param>
/// <param name="Data">The <c>data</c> lines joined by LF with the trailing LF removed.</param>
/// <param name="LastEventId">The last event ID string at the time of dispatch.</param>
internal readonly record struct EventStreamEvent(string Type, string Data, string LastEventId);

/// <summary>
/// The event-stream parser of HTML §9.2.6 ("Interpreting an event stream"): bytes in, events out. It accepts the stream in chunks of any
/// size, in any split (a line ending may straddle two chunks), and never fails on content; only size limits stop it.
/// </summary>
/// <remarks>
/// <para><b>Untrusted input.</b> A line longer than <see cref="MaxLineBytes"/> or an event whose data and name together exceed
/// <see cref="MaxEventBytes"/> sets <see cref="Overflowed"/> and stops the parser; the owner then fails the connection. Memory use is
/// bounded by those two limits plus the chunk being parsed. Invalid UTF-8 decodes to U+FFFD. Parsing is linear in the input.</para>
/// <para>Threading: not thread-safe; one parser per connection.</para>
/// </remarks>
internal sealed class EventStreamParser
{
    /// <summary>The longest line accepted, in bytes.</summary>
    internal const int MaxLineBytes = 16 * 1024 * 1024;

    /// <summary>The most bytes of one event's data and name accepted.</summary>
    internal const int MaxEventBytes = 16 * 1024 * 1024;

    /// <summary>The largest reconnection time a <c>retry</c> field sets, in milliseconds (one day); larger values are clamped.</summary>
    internal const long MaxReconnectionTime = 24L * 60 * 60 * 1000;

    private static readonly byte[] s_bom = [0xEF, 0xBB, 0xBF];

    private readonly Action<EventStreamEvent> _dispatch;
    private readonly ArrayBufferWriter<byte> _line = new();
    private readonly StringBuilder _data = new();
    private string _eventType = "";
    private string _lastEventIdBuffer;
    private string _lastEventId;
    private bool _skipLineFeed;
    private int _bomMatched;
    private bool _bomDone;
    private int _eventBytes;

    /// <summary>Creates a parser.</summary>
    /// <param name="dispatch">Called for each event, in order; a callback that closes the connection can set <see cref="Stopped"/>.</param>
    /// <param name="lastEventId">The last event ID string carried over from the previous connection; empty for the first.</param>
    internal EventStreamParser(Action<EventStreamEvent> dispatch, string lastEventId = "")
    {
        _dispatch = dispatch;
        _lastEventIdBuffer = lastEventId;
        _lastEventId = lastEventId;
    }

    /// <summary>The reconnection time the stream set with <c>retry</c>, in milliseconds, or null while it set none.</summary>
    internal long? ReconnectionTime { get; private set; }

    /// <summary>The last event ID string.</summary>
    internal string LastEventId => _lastEventId;

    /// <summary>True when a size limit was exceeded; the parser ignores further input.</summary>
    internal bool Overflowed { get; private set; }

    /// <summary>Set by the owner to ignore the rest of the input (the connection was closed from an event handler).</summary>
    internal bool Stopped { get; set; }

    /// <summary>Parses a chunk of the stream.</summary>
    internal void Feed(ReadOnlySpan<byte> chunk)
    {
        int i = 0;
        // A UTF-8 byte order mark at the very start of the stream is skipped (HTML §9.2.6, "UTF-8 decode").
        while (!_bomDone && i < chunk.Length)
        {
            if (chunk[i] == s_bom[_bomMatched])
            {
                _bomMatched++;
                i++;
                if (_bomMatched == s_bom.Length)
                {
                    _bomDone = true;
                    _bomMatched = 0;
                }
            }
            else
            {
                // Not a BOM: the bytes held back belong to the first line.
                _bomDone = true;
                AppendToLine(s_bom.AsSpan(0, _bomMatched));
                _bomMatched = 0;
            }
        }

        for (; i < chunk.Length; i++)
        {
            if (Overflowed || Stopped)
            {
                return;
            }

            byte b = chunk[i];
            if (_skipLineFeed)
            {
                _skipLineFeed = false;
                if (b == (byte)'\n')
                {
                    continue;
                }
            }

            if (b == (byte)'\n')
            {
                ProcessLine();
            }
            else if (b == (byte)'\r')
            {
                _skipLineFeed = true;
                ProcessLine();
            }
            else
            {
                // Collect a run of ordinary bytes at once.
                int end = i + 1;
                while (end < chunk.Length && chunk[end] is not ((byte)'\n' or (byte)'\r'))
                {
                    end++;
                }

                AppendToLine(chunk[i..end]);
                i = end - 1;
            }
        }
    }

    /// <summary>
    /// The end of the stream: a partial last line and an event that was not terminated by a blank line are discarded, as the standard says.
    /// A stream that ends inside the byte order mark discards those bytes too.
    /// </summary>
    internal void Finish()
    {
        _line.ResetWrittenCount();
        _data.Clear();
        _eventType = "";
    }

    private void AppendToLine(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0 || Overflowed)
        {
            return;
        }

        if (_line.WrittenCount + bytes.Length > MaxLineBytes)
        {
            Overflowed = true;
            return;
        }

        _line.Write(bytes);
    }

    // HTML §9.2.6 "Parsing an event stream": one complete line.
    private void ProcessLine()
    {
        ReadOnlySpan<byte> line = _line.WrittenSpan;
        if (line.Length == 0)
        {
            DispatchEvent();
            return;
        }

        if (line[0] == (byte)':')
        {
            _line.ResetWrittenCount();
            return;
        }

        int colon = line.IndexOf((byte)':');
        ReadOnlySpan<byte> field = colon < 0 ? line : line[..colon];
        ReadOnlySpan<byte> value = colon < 0 ? default : line[(colon + 1)..];
        if (!value.IsEmpty && value[0] == (byte)' ')
        {
            value = value[1..];
        }

        ProcessField(field, value);
        _line.ResetWrittenCount();
    }

    private void ProcessField(ReadOnlySpan<byte> field, ReadOnlySpan<byte> value)
    {
        if (field.SequenceEqual("event"u8))
        {
            _eventType = Decode(value);
            CountEventBytes(value.Length);
        }
        else if (field.SequenceEqual("data"u8))
        {
            _data.Append(Decode(value)).Append('\n');
            CountEventBytes(value.Length + 1);
        }
        else if (field.SequenceEqual("id"u8))
        {
            if (value.IndexOf((byte)0) < 0)
            {
                _lastEventIdBuffer = Decode(value);
            }
        }
        else if (field.SequenceEqual("retry"u8))
        {
            // Only ASCII digits make a valid time; a value of more than the cap is clamped.
            if (!value.IsEmpty && value.IndexOfAnyExceptInRange((byte)'0', (byte)'9') < 0)
            {
                long ms = 0;
                foreach (byte digit in value)
                {
                    ms = Math.Min(MaxReconnectionTime, (ms * 10) + (digit - '0'));
                }

                ReconnectionTime = ms;
            }
        }
    }

    private void CountEventBytes(int n)
    {
        _eventBytes += n;
        if (_eventBytes > MaxEventBytes)
        {
            Overflowed = true;
        }
    }

    // HTML §9.2.6 "dispatch the event".
    private void DispatchEvent()
    {
        _line.ResetWrittenCount();
        _lastEventId = _lastEventIdBuffer;
        if (_data.Length == 0)
        {
            _eventType = "";
            _eventBytes = 0;
            return;
        }

        string data = _data.ToString(0, _data.Length - 1);
        string type = _eventType.Length == 0 ? "message" : _eventType;
        _data.Clear();
        _eventType = "";
        _eventBytes = 0;
        _dispatch(new EventStreamEvent(type, data, _lastEventId));
    }

    private static string Decode(ReadOnlySpan<byte> bytes) => new UTF8Encoding(false, false).GetString(bytes);
}
