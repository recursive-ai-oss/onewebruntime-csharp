using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;
using File = RecursiveAI.OneWebRuntime.Files.File;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class EncodingAndFilesTests
{
    [Theory]
    [InlineData("utf-8", "e282ac", "\u20ac")]
    [InlineData("utf8", "efbbbf41", "A")]
    [InlineData("windows-1252", "80e9", "\u20ac\u00e9")]
    [InlineData("latin1", "80", "\u20ac")]
    [InlineData("iso-8859-2", "a1", "\u0104")]
    [InlineData("shift_jis", "82a0", "\u3042")]
    [InlineData("euc-jp", "a4a2", "\u3042")]
    [InlineData("gbk", "b0a1", "\u554a")]
    [InlineData("gb18030", "81308130", "\u0080")]
    [InlineData("big5", "a440", "\u4e00")]
    [InlineData("euc-kr", "b0a1", "\uac00")]
    [InlineData("utf-16le", "fffe4100", "A")]
    [InlineData("utf-16be", "0041", "A")]
    [InlineData("iso-2022-jp", "1b244224221b2842", "\u3042")]
    [InlineData("x-user-defined", "80", "\uf780")]
    public void Decodes(string label, string hex, string expected)
    {
        var d = new TextDecoder(label);
        Assert.Equal(expected, d.Decode(Convert.FromHexString(hex)));
    }

    [Fact]
    public void Invalid_sequences_become_replacement_characters_or_throw_when_fatal()
    {
        byte[] bad = [0x61, 0xFF, 0xE2, 0x82];
        Assert.Equal("a\ufffd\ufffd", new TextDecoder("utf-8").Decode(bad));
        Assert.ThrowsAny<ArgumentException>(() => new TextDecoder("utf-8", new TextDecoderOptions { Fatal = true }).Decode(bad));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextDecoder("nonsense"));
        Assert.ThrowsAny<ArgumentException>(() => new TextDecoder("replacement"));
    }

    [Fact]
    public void Streaming_decode_keeps_partial_sequences_and_the_bom_rule()
    {
        var d = new TextDecoder();
        Assert.Equal("", d.Decode(new byte[] { 0xE2, 0x82 }, new TextDecodeOptions { Stream = true }));
        Assert.Equal("\u20ac", d.Decode(new byte[] { 0xAC }));
        Assert.Equal("x", d.Decode(new byte[] { 0xEF, 0xBB, 0xBF, 0x78 }));
        Assert.Equal("\ufeffx", new TextDecoder("utf-8", new TextDecoderOptions { IgnoreBOM = true }).Decode(new byte[] { 0xEF, 0xBB, 0xBF, 0x78 }));
    }

    [Fact]
    public void Encoder_replaces_lone_surrogates_and_encodeInto_stops_at_whole_code_points()
    {
        var e = new TextEncoder();
        Assert.Equal(new byte[] { 0xEF, 0xBF, 0xBD }, e.Encode("\ud800").ToArray());
        Memory<byte> dest = new byte[5];
        var r = e.EncodeInto("a\u20ac\u20ac", dest);
        Assert.Equal(2UL, r.Read);
        Assert.Equal(4UL, r.Written);
    }

    [Fact]
    public void Every_index_decodes_without_loading_errors()
    {
        // Each single-byte encoding decodes all 256 byte values (unassigned ones as U+FFFD) without throwing.
        foreach (string label in new[] { "ibm866", "iso-8859-3", "iso-8859-6", "koi8-u", "macintosh", "windows-874", "windows-1258", "x-mac-cyrillic", "iso-8859-16" })
        {
            byte[] all = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            Assert.Equal(256, new TextDecoder(label).Decode(all).Length);
        }
    }

    [Fact]
    public void Base64_follows_the_forgiving_algorithm()
    {
        Assert.Equal("hello", Base64.Atob("aGVsbG8="));
        Assert.Equal("hello", Base64.Atob(" aGVs\nbG8 "));
        Assert.Equal("hello", Base64.Atob("aGVsbG8"));
        Assert.Equal("aGVsbG8=", Base64.Btoa("hello"));
        Assert.Equal("InvalidCharacterError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => Base64.Atob("a")).Name);
        Assert.Equal("InvalidCharacterError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => Base64.Atob("ab=c")).Name);
        Assert.Equal("InvalidCharacterError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => Base64.Btoa("\u0100")).Name);
        Assert.Equal("\u00ff\u00fe", Base64.Atob(Base64.Btoa("\u00ff\u00fe")));
    }

    [Fact]
    public async Task Blob_slice_text_and_type()
    {
        var b = new Blob(["Hello, ", new Blob(["world"])], new BlobPropertyBag { Type = "Text/Plain" });
        Assert.Equal("text/plain", b.Type);
        Assert.Equal(12UL, b.Size);
        Assert.Equal("world", await b.Slice(-5).Text());
        Assert.Equal("lo", await b.Slice(3, 5, "x/y").Text());
        Assert.Equal("x/y", b.Slice(3, 5, "x/y").Type);
        Assert.Equal(0UL, b.Slice(100).Size);
        Assert.Equal("", new Blob([], new BlobPropertyBag { Type = "\u00e9" }).Type);
        var f = new File(["a"], "dir/x.txt", new FilePropertyBag { LastModified = 5 });
        Assert.Equal("dir:x.txt", f.Name);
        Assert.Equal(5, f.LastModified);
    }

    [Fact]
    public void FileReader_fires_events_in_order_from_queued_tasks()
    {
        var ctx = WebContext.CreateManual();
        using var scope = WebContext.Enter(ctx);
        var reader = new FileReader();
        List<string> events = [];
        reader.EventSink = (t, l, tot) => events.Add($"{t}:{l}/{tot}");
        reader.ReadAsText(new Blob(["abc"]));
        Assert.Equal(FileReader.Loading, reader.ReadyState);
        Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => reader.ReadAsText(new Blob(["x"])));
        ctx.Drain();
        Assert.Equal(["loadstart:0/3", "progress:3/3", "load:3/3", "loadend:3/3"], events);
        Assert.Equal("abc", reader.Result!.Value.As1());
        events.Clear();
        reader.ReadAsDataURL(new Blob(["hi"], new BlobPropertyBag { Type = "text/plain" }));
        reader.Abort();
        ctx.Drain();
        // Aborting before the first task ran cancels the queued loadstart too.
        Assert.Equal(["abort:0/0", "loadend:0/0"], events);
        Assert.Null(reader.Result);
    }

    [Fact]
    public async Task Blob_urls_resolve_until_revoked_through_the_resolver_seam()
    {
        var ctx = WebContext.CreateManual("https://example.com");
        string url;
        // The scope is per thread: it must not stay entered across an await, which may resume on another thread and leave this one with a manual context.
        using (WebContext.Enter(ctx))
        {
            var blob = new Blob(["data"], new BlobPropertyBag { Type = "text/plain" });
            url = Url.URL.CreateObjectURL(blob);
        }

        Assert.StartsWith("blob:https://example.com/", url);
        var resolver = new BlobUrlResolver(ctx.BlobUrls, Host.DenyAllResolver.Instance);
        using (Host.ResourceResponse r = await resolver.FetchAsync(new Host.ResourceRequest(new Uri(url), Host.ResourceKind.Fetch), default))
        {
            using var reader = new StreamReader(r.Body);
            Assert.Equal("data", await reader.ReadToEndAsync());
        }

        using (WebContext.Enter(ctx))
        {
            Url.URL.RevokeObjectURL(url + "#frag");
        }

        await Assert.ThrowsAsync<Host.ResourceResolverException>(async () => await resolver.FetchAsync(new Host.ResourceRequest(new Uri(url), Host.ResourceKind.Fetch), default));
    }

    [Fact]
    public void StructuredClone_copies_deeply_keeps_cycles_and_rejects_functions()
    {
        var obj = new Dictionary<string, object?> { ["n"] = 1, ["s"] = "x", ["d"] = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var list = new List<object?> { obj, obj, new byte[] { 1, 2 } };
        obj["self"] = list;
        var copy = (List<object?>)StructuredClone.Clone(list)!;
        Assert.NotSame(list, copy);
        Assert.Same(copy[0], copy[1]);
        var copyObj = (Dictionary<string, object?>)copy[0]!;
        Assert.Same(copy, copyObj["self"]);
        Assert.Equal(1.0, copyObj["n"]);
        Assert.NotSame(list[2], copy[2]);
        Assert.Equal("DataCloneError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => StructuredClone.Clone(new Action(() => { }))).Name);
        Assert.Equal("DataCloneError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => StructuredClone.Clone(new object())).Name);

        object? deep = null;
        for (int i = 0; i < 5000; i++)
        {
            deep = new List<object?> { deep };
        }

        Assert.Equal("DataCloneError", Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => StructuredClone.Clone(deep)).Name);
    }

    [Fact]
    public void StructuredClone_at_the_depth_limit_fits_a_one_megabyte_stack()
    {
        // The serializer and deserializer walk containers with a work stack, so a graph at the limit must clone on a thread with
        // the smallest stack a supported OS gives the main or a pool thread (1 MB on Windows).
        Exception? failure = null;
        int depthSeen = 0;
        string? overLimit = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                object? Chain(int levels)
                {
                    object? node = null;
                    for (int i = 0; i < levels; i++)
                    {
                        node = (i % 3) switch
                        {
                            0 => new List<object?> { node },
                            1 => new Dictionary<string, object?> { ["k"] = node },
                            _ => new Dictionary<object, object?> { ["m"] = node },
                        };
                    }

                    return node;
                }

                object? copy = StructuredClone.Clone(Chain(StructuredSerializer.MaxDepth));
                for (object? n = copy; n is not null; depthSeen++)
                {
                    n = n switch
                    {
                        List<object?> l => l[0],
                        Dictionary<string, object?> d => d["k"],
                        Dictionary<object, object?> m => m["m"],
                        _ => throw new InvalidOperationException("unexpected " + n.GetType()),
                    };
                }

                overLimit = Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => StructuredClone.Clone(Chain(StructuredSerializer.MaxDepth + 1))).Name;
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        Assert.Equal(StructuredSerializer.MaxDepth, depthSeen);
        Assert.Equal("DataCloneError", overLimit);
    }

    [Fact]
    public void StructuredClone_transfers_buffers_and_clones_blobs()
    {
        byte[] buffer = [9, 9, 9];
        Assert.Same(buffer, StructuredClone.Clone(buffer, [buffer]));
        Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => StructuredClone.Clone(buffer, [buffer, buffer]));
        var f = new File(["abc"], "n.txt", new FilePropertyBag { Type = "text/plain", LastModified = 7 });
        var fc = (File)StructuredClone.Clone(f)!;
        Assert.NotSame(f, fc);
        Assert.Equal(("n.txt", 7L, "text/plain", 3UL), (fc.Name, fc.LastModified, fc.Type, fc.Size));
    }

    [Fact]
    public void Wpt_encoding_resources_decode_per_the_indexes()
    {
        string? root = Environment.GetEnvironmentVariable("ONEWEBRUNTIME_WPT");
        if (root is null)
        {
            return;
        }

        // The Encoding Standard's own label table, as WPT publishes it, must resolve every label to the right name.
        string path = Path.Combine(root, "encoding", "resources", "encodings.js");
        string text = System.IO.File.ReadAllText(path);
        int checkedLabels = 0;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"labels\":\\s*\\[(?<l>[^\\]]*)\\],\\s*\"name\":\\s*\"(?<n>[^\"]+)\""))
        {
            foreach (System.Text.RegularExpressions.Match l in System.Text.RegularExpressions.Regex.Matches(m.Groups["l"].Value, "\"([^\"]+)\""))
            {
                string label = l.Groups[1].Value;
                WebEncoding? e = WebEncoding.ForLabel(label);
                Assert.True(e is not null && e.Name == m.Groups["n"].Value, $"{label} -> {e?.Name} expected {m.Groups["n"].Value}");
                checkedLabels++;
            }
        }

        Assert.True(checkedLabels > 200);
    }

    [Fact]
    public async Task Blob_text_stream_decodes_utf8_and_drops_a_byte_order_mark_split_across_chunks()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, 0x68, 0xC3, 0xA9, 0x21];
        Blob blob = new([(object)bytes]);
        var reader = new Streams.ReadableStreamDefaultReader(blob.TextStream());
        System.Text.StringBuilder sb = new();
        while (true)
        {
            var r = await reader.Read();
            if (r.Done == true)
            {
                break;
            }

            sb.Append((string)r.Value!);
        }

        Assert.Equal("hé!", sb.ToString());
    }

    [Fact]
    public void File_clone_state_round_trips_and_rejects_damaged_payloads()
    {
        File file = new([(object)new byte[] { 1, 2, 3 }], "näme.bin", new FilePropertyBag { Type = "application/x-test", LastModified = 1234 });
        (string tag, byte[] payload) = RecursiveAI.OneWebRuntime.Html.FileCloneState.Serialize(file)!.Value;
        File back = Assert.IsType<File>(RecursiveAI.OneWebRuntime.Html.FileCloneState.Deserialize(tag, payload));
        Assert.Equal(("näme.bin", "application/x-test", 1234L, 3UL), (back.Name, back.Type, back.LastModified, back.Size));
        Assert.Null(RecursiveAI.OneWebRuntime.Html.FileCloneState.Deserialize("Other", payload));
        for (int cut = 0; cut < payload.Length; cut++)
        {
            byte[] truncated = payload[..cut];
            Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => RecursiveAI.OneWebRuntime.Html.FileCloneState.Deserialize(tag, truncated));
        }

        byte[] huge = [1, 0xFF, 0xFF, 0xFF, 0xFF];
        Assert.Throws<RecursiveAI.OneWebRuntime.Dom.DomException>(() => RecursiveAI.OneWebRuntime.Html.FileCloneState.Deserialize("Blob", huge));
    }
}
