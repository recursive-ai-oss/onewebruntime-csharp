using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Net;

public sealed class EventStreamParserTests
{
    private static List<EventStreamEvent> Parse(params string[] chunks)
    {
        List<EventStreamEvent> events = [];
        var parser = new EventStreamParser(events.Add);
        foreach (string chunk in chunks)
        {
            parser.Feed(System.Text.Encoding.UTF8.GetBytes(chunk));
        }

        parser.Finish();
        return events;
    }

    [Fact]
    public void Data_lines_join_with_line_feeds_and_the_event_name_and_id_are_carried()
    {
        List<EventStreamEvent> e = Parse("data: one\ndata: two\n\nevent: ping\nid: 7\ndata: x\n\n");
        Assert.Equal(2, e.Count);
        Assert.Equal(new EventStreamEvent("message", "one\ntwo", ""), e[0]);
        Assert.Equal(new EventStreamEvent("ping", "x", "7"), e[1]);
    }

    [Fact]
    public void All_three_line_endings_work_even_when_split_across_chunks()
    {
        Assert.Equal(["a", "b", "c"], Parse("data:a\r\rdata:b\n\ndata:c\r\n\r\n").Select(x => x.Data).ToArray());
        Assert.Equal(["a", "b"], Parse("data:a\r", "\n\r", "\ndata:b\r\n", "\r\n").Select(x => x.Data).ToArray());
        Assert.Equal(["ab"], Parse("da", "ta:a", "b\n", "\n").Select(x => x.Data).ToArray());
    }

    [Fact]
    public void Comments_unknown_fields_and_events_without_data_are_ignored_and_one_leading_space_is_dropped()
    {
        List<EventStreamEvent> e = Parse(": comment\nfoo: bar\nevent: lost\n\ndata:  two spaces\n\ndata\n\ndata:\ndata:\n\n");
        Assert.Equal([" two spaces", "", "\n"], e.Select(x => x.Data).ToArray());
        Assert.All(e, x => Assert.Equal("message", x.Type));
    }

    [Fact]
    public void A_byte_order_mark_at_the_start_is_skipped_even_when_split_and_a_false_start_is_data()
    {
        List<EventStreamEvent> events = [];
        var parser = new EventStreamParser(events.Add);
        parser.Feed([0xEF]);
        parser.Feed([0xBB, 0xBF, (byte)'d']);
        parser.Feed("ata: bom\n\n"u8);
        Assert.Equal(["bom"], events.Select(x => x.Data).ToArray());
        List<EventStreamEvent> second = [];
        var other = new EventStreamParser(second.Add);
        other.Feed([0xEF, 0xBB, (byte)'x']);
        other.Feed("\n\n"u8);
        Assert.Empty(second);
    }

    [Fact]
    public void An_unterminated_event_at_the_end_of_the_stream_is_discarded()
    {
        Assert.Equal(["done"], Parse("data: done\n\ndata: partial").Select(x => x.Data).ToArray());
        Assert.Empty(Parse("data: partial\n"));
    }

    [Fact]
    public void The_last_event_id_persists_across_events_and_ids_with_nul_are_ignored()
    {
        List<EventStreamEvent> e = Parse("id: 1\ndata: a\n\ndata: b\n\nid: x\0y\ndata: c\n\nid\ndata: d\n\n");
        Assert.Equal(["1", "1", "1", ""], e.Select(x => x.LastEventId).ToArray());
    }

    [Fact]
    public void Retry_sets_the_reconnection_time_only_for_digits_and_is_clamped()
    {
        var parser = new EventStreamParser(_ => { });
        parser.Feed("retry: abc\n"u8);
        Assert.Null(parser.ReconnectionTime);
        parser.Feed("retry: 1500\n"u8);
        Assert.Equal(1500, parser.ReconnectionTime);
        parser.Feed("retry: 99999999999999999999999\n"u8);
        Assert.Equal(EventStreamParser.MaxReconnectionTime, parser.ReconnectionTime);
        parser.Feed("retry: -5\n"u8);
        Assert.Equal(EventStreamParser.MaxReconnectionTime, parser.ReconnectionTime);
    }

    [Fact]
    public void Invalid_utf8_decodes_to_replacement_characters_and_oversized_lines_overflow()
    {
        List<EventStreamEvent> e = Parse("data: a\u00ff\n\n");
        Assert.Equal("a\u00ff", e[0].Data);
        List<EventStreamEvent> bad = [];
        var parser = new EventStreamParser(bad.Add);
        parser.Feed([(byte)'d', (byte)'a', (byte)'t', (byte)'a', (byte)':', 0xC3, (byte)'\n', (byte)'\n']);
        Assert.Equal("\uFFFD", bad[0].Data);

        var big = new EventStreamParser(_ => { });
        byte[] chunk = new byte[1 << 20];
        Array.Fill(chunk, (byte)'x');
        for (int i = 0; i <= EventStreamParser.MaxLineBytes / chunk.Length && !big.Overflowed; i++)
        {
            big.Feed(chunk);
        }

        Assert.True(big.Overflowed);
    }

    [Fact]
    public void Random_input_never_throws_and_is_deterministic_chunking_invariant()
    {
        var rng = new Random(12345);
        string alphabet = "data:event:id:retry:\r\n\0 x1\u00e9";
        for (int round = 0; round < 200; round++)
        {
            byte[] input = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 200).Select(_ => alphabet[rng.Next(alphabet.Length)])));
            List<EventStreamEvent> whole = [];
            var a = new EventStreamParser(whole.Add);
            a.Feed(input);
            List<EventStreamEvent> split = [];
            var b = new EventStreamParser(split.Add);
            int pos = 0;
            while (pos < input.Length)
            {
                int n = Math.Min(rng.Next(1, 7), input.Length - pos);
                b.Feed(input.AsSpan(pos, n));
                pos += n;
            }

            Assert.Equal(whole, split);
        }
    }
}

public sealed class EventSourceTests
{
    private static List<string> Record(EventSource source)
    {
        List<string> log = [];
        source.On("open", _ => log.Add("open"));
        source.On("error", _ => log.Add("error:" + source.ReadyState));
        source.On("message", e => log.Add("message:" + ((MessageEvent)e).Data + ":" + ((MessageEvent)e).LastEventId));
        source.On("tick", e => log.Add("tick:" + ((MessageEvent)e).Data));
        return log;
    }

    private static ResourceResponse Stream(PipeStream pipe, string type = "text/event-stream", int status = 200) =>
        new(status, pipe) { Headers = [new KeyValuePair<string, string>("Content-Type", type)] };

    [Fact]
    public void A_stream_opens_dispatches_named_and_default_events_and_sends_the_event_stream_headers()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/events", _ => Stream(pipe));
        var es = new EventSource(new string('/', 0) + "/events");
        Assert.Equal(EventSource.Connecting, es.ReadyState);
        Assert.Equal("https://app.test/events", es.Url);
        List<string> log = Record(es);
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        Assert.Equal(["open"], log);
        SeenRequest seen = h.Resolver.Seen[0];
        Assert.Equal("text/event-stream", seen.Header("accept"));
        Assert.Equal("no-store", seen.Header("cache-control"));
        Assert.Null(seen.Header("last-event-id"));
        Assert.Equal(ResourceKind.EventSource, seen.Request.Kind);
        pipe.Push("data: one\nid: 1\n\nevent: tick\ndata: t\n\n");
        h.PumpUntil(() => log.Count == 3);
        pipe.Push("data: part");
        pipe.Push("ial\n\n");
        h.PumpUntil(() => log.Count == 4);
        Assert.Equal(["open", "message:one:1", "tick:t", "message:partial:1"], log);
        es.Close();
        Assert.Equal(EventSource.Closed, es.ReadyState);
        h.Pump(10);
        Assert.Equal(4, log.Count);
    }

    [Fact]
    public void When_the_stream_ends_it_reconnects_after_the_delay_with_the_last_event_id_and_retry_changes_the_delay()
    {
        using var h = new NetHarness();
        var first = new PipeStream();
        var second = new PipeStream();
        int calls = 0;
        h.Resolver.Route("https://app.test/ev", _ => Stream(++calls == 1 ? first : second));
        var es = new EventSource("https://app.test/ev");
        List<string> log = Record(es);
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        first.Push("retry: 1000\nid: 42\ndata: a\n\n");
        first.Complete();
        h.PumpUntil(() => log.Contains("error:0"));
        Assert.Equal(["open", "message:a:42", "error:0"], log);
        Assert.Equal(EventSource.Connecting, es.ReadyState);
        Assert.Single(h.Resolver.Seen);
        h.Clock.Advance(TimeSpan.FromMilliseconds(999));
        h.Pump(10);
        Assert.Single(h.Resolver.Seen);
        h.Clock.Advance(TimeSpan.FromMilliseconds(2));
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        Assert.Equal(2, h.Resolver.Seen.Count);
        Assert.Equal("42", h.Resolver.Seen[1].Header("last-event-id"));
        second.Push("data: b\n\n");
        h.PumpUntil(() => log.Count == 5);
        Assert.Equal("message:b:42", log[^1]);
    }

    [Fact]
    public void A_network_error_reestablishes_with_the_default_delay_and_a_wrong_status_or_type_fails_for_good()
    {
        using var h = new NetHarness();
        int calls = 0;
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/flaky", _ => ++calls == 1 ? throw new ResourceResolverException("down") : Stream(pipe));
        var es = new EventSource("https://app.test/flaky");
        List<string> log = Record(es);
        h.PumpUntil(() => log.Count == 1);
        Assert.Equal(["error:0"], log);
        h.Clock.Advance(TimeSpan.FromMilliseconds(2999));
        h.Pump(10);
        Assert.Equal(1, calls);
        h.Clock.Advance(TimeSpan.FromMilliseconds(2));
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        Assert.Equal(["error:0", "open"], log);

        h.Resolver.Text("https://app.test/404", "no", "text/event-stream", 404);
        var notFound = new EventSource("https://app.test/404");
        List<string> notFoundLog = Record(notFound);
        h.PumpUntil(() => notFoundLog.Count == 1);
        Assert.Equal(["error:2"], notFoundLog);

        h.Resolver.Text("https://app.test/html", "<p>", "text/html");
        var wrongType = new EventSource("https://app.test/html");
        h.PumpUntil(() => wrongType.ReadyState == EventSource.Closed);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        h.Pump(10);
        Assert.Equal(EventSource.Closed, wrongType.ReadyState);

        h.Resolver.Text("https://app.test/204", "", "text/event-stream", 204);
        var empty = new EventSource("https://app.test/204");
        h.PumpUntil(() => empty.ReadyState == EventSource.Closed);
    }

    [Fact]
    public void Close_from_a_handler_stops_further_events_and_reconnection_and_with_credentials_is_passed_on()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/c", _ => Stream(pipe));
        var es = new EventSource("https://app.test/c", new EventSourceInit { WithCredentials = true });
        Assert.True(es.WithCredentials);
        List<string> log = [];
        es.On("message", e =>
        {
            log.Add(((MessageEvent)e).Data!.ToString()!);
            es.Close();
        });
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        Assert.Equal("include", h.Resolver.Seen[0].Request.Credentials);
        pipe.Push("data: 1\n\ndata: 2\n\n");
        h.PumpUntil(() => log.Count == 1);
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        h.Pump(20);
        Assert.Equal(["1"], log);
        Assert.Equal(EventSource.Closed, es.ReadyState);
        Assert.Single(h.Resolver.Seen);
    }

    [Fact]
    public void An_invalid_url_is_a_syntax_error_and_a_cross_origin_stream_reports_its_own_origin()
    {
        using var h = new NetHarness();
        Assert.Equal("SyntaxError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => new EventSource("http://[bad")).Name);
        var pipe = new PipeStream();
        h.Resolver.Route("https://other.test/s", _ => new ResourceResponse(200, pipe) { Headers = [new("Content-Type", "text/event-stream"), new("Access-Control-Allow-Origin", "*")] });
        var es = new EventSource("https://other.test/s");
        string? origin = null;
        es.On("message", e => origin = ((MessageEvent)e).Origin);
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        pipe.Push("data: x\n\n");
        h.PumpUntil(() => origin is not null);
        Assert.Equal("https://other.test", origin);
    }

    [Fact]
    public void A_stream_that_overflows_the_parser_limits_fails_the_connection()
    {
        using var h = new NetHarness();
        var pipe = new PipeStream();
        h.Resolver.Route("https://app.test/big", _ => Stream(pipe));
        var es = new EventSource("https://app.test/big");
        h.PumpUntil(() => es.ReadyState == EventSource.Open);
        byte[] chunk = new byte[1 << 20];
        Array.Fill(chunk, (byte)'x');
        for (int i = 0; i < 20 && es.ReadyState != EventSource.Closed; i++)
        {
            pipe.Push(chunk);
            h.Pump(3);
        }

        h.PumpUntil(() => es.ReadyState == EventSource.Closed);
    }
}
