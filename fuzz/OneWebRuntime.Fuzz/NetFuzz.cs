using System;
using System.Collections.Generic;
using System.Linq;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Fuzz;

/// <summary>Fuzz targets for the parsers of network input: the event-stream parser and the header-value and media-type parsers.</summary>
internal static class NetTargets
{
    internal static readonly string[] EventStreamSeeds =
    [
        "data: a\n\ndata: b\ndata: c\n\n", "event: ping\nid: 7\nretry: 1500\ndata: x\n\n", "\uFEFFdata: bom\r\n\r\n", ":comment\ndata\n\n",
        "data: a\rdata: b\r\n\n", "id: \0x\ndata: y\n\n", "retry: abc\nretry: 99999999999999999999\n\n", "event\ndata\n\n", "field-without-colon\n\n",
    ];

    internal static readonly string[] HeaderSeeds =
    [
        "a, b, c", "\"a,b\", c", "text/html;q=\"x,y\", *", " , ,a,, ", "\"unterminated, x", "\u00c3\u00a9, \u00c3", "a\\\",b", "\t x \t,\t y",
    ];

    /// <summary>
    /// Event-stream parser. The first byte picks a chunking; invariants: never throws, and feeding the input in pieces yields exactly the
    /// events, last event ID and reconnection time that feeding it whole yields.
    /// </summary>
    internal static void EventStream(ReadOnlySpan<byte> data)
    {
        if (data.Length > 8192)
        {
            data = data[..8192];
        }

        int step = data.Length == 0 ? 1 : 1 + data[0] % 7;
        byte[] input = data.ToArray();
        (List<EventStreamEvent> Events, string Id, long? Retry) whole = Run(input, input.Length == 0 ? 1 : input.Length);
        (List<EventStreamEvent> Events, string Id, long? Retry) pieces = Run(input, step);
        if (!whole.Events.SequenceEqual(pieces.Events) || whole.Id != pieces.Id || whole.Retry != pieces.Retry)
        {
            throw new InvalidOperationException("chunking changed the result (step " + step + ")");
        }

        static (List<EventStreamEvent>, string, long?) Run(byte[] bytes, int chunk)
        {
            List<EventStreamEvent> events = [];
            EventStreamParser parser = new(events.Add);
            for (int i = 0; i < bytes.Length; i += chunk)
            {
                parser.Feed(bytes.AsSpan(i, Math.Min(chunk, bytes.Length - i)));
            }

            parser.Finish();
            return (events, parser.LastEventId, parser.ReconnectionTime);
        }
    }

    /// <summary>
    /// Header value splitting and media type parsing. Invariants: never throws; no split value has leading or trailing HTTP whitespace;
    /// a parsed media type serializes to something that parses to the same serialization.
    /// </summary>
    internal static void HeaderValue(ReadOnlySpan<byte> data)
    {
        if (data.Length > 8192)
        {
            data = data[..8192];
        }

        // Header values reach the parser isomorphic-decoded (one char per byte).
        string value = string.Create(data.Length, data.ToArray(), static (span, bytes) =>
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                span[i] = (char)bytes[i];
            }
        });
        foreach (string part in HeaderValueParser.GetDecodeAndSplit(value))
        {
            if (part.Length > 0 && (part[0] is ' ' or '\t' or '\r' or '\n' || part[^1] is ' ' or '\t' or '\r' or '\n'))
            {
                throw new InvalidOperationException("split value keeps whitespace: [" + part + "]");
            }
        }

        Fetch.MimeType? mime = Fetch.MimeType.Parse(value);
        if (mime is not null)
        {
            string text = mime.ToString();
            if (Fetch.MimeType.Parse(text)?.ToString() != text)
            {
                throw new InvalidOperationException("media type does not round-trip: " + text);
            }
        }
    }

    internal static readonly string[] WebVttSeeds =
    [
        "WEBVTT\n\none\n00:00.500 --> 00:01.500 line:-2 size:80% align:start\nHello <b>there</b>\n",
        "WEBVTT x\r\nKind: captions\r\n\r\n00:00:02.000-->00:00:03.000 line:10%,end position:20%,line-left vertical:rl\r\nBye\r\n",
        "\uFEFFWEBVTT\n\nNOTE\n\nSTYLE\n::cue {}\n\n123456:00:00.000 --> 99:59.999\n-->\n",
    ];

    internal static void WebVtt(ReadOnlySpan<byte> data)
    {
        List<Media.WebVttCue>? cues = Media.WebVttParser.Parse(System.Text.Encoding.UTF8.GetString(data));
        foreach (Media.WebVttCue cue in cues ?? [])
        {
            if (!double.IsFinite(cue.Start) || !double.IsFinite(cue.End) || cue.Start < 0 || cue.End < 0
                || cue.Size is not (>= 0 and <= 100) || cue.Position is < 0 or > 100 || cue.Line is { } line && !double.IsFinite(line)
                || cue.Text.Contains('\r', StringComparison.Ordinal) || cue.Text.Contains("\n\n", StringComparison.Ordinal))
            {
                throw new InvalidOperationException("bad cue: " + cue.Start + " " + cue.End + " " + cue.Text);
            }
        }
    }
}
