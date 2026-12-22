using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Encoding;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Streams;
using RecursiveAI.OneWebRuntime.Url;
using File = RecursiveAI.OneWebRuntime.Files.File;

namespace RecursiveAI.OneWebRuntime.Fetch;

/// <summary>
/// A Fetch "body" (§2.2.? "body"): a stream and, when the body came from bytes the engine holds, the source bytes. A body made from bytes
/// builds its <see cref="ReadableStream"/> only when something asks for it, so a request or response that is only read with
/// <c>text()</c> or <c>json()</c> never creates one; that, and cloning by sharing the immutable bytes, is invisible to callers.
/// </summary>
/// <remarks>Threading: event-loop thread only.</remarks>
internal sealed class FetchBody
{
    /// <summary>The most bytes a body consumer buffers (<c>text()</c>, <c>arrayBuffer()</c> and the rest); a larger body is a <c>RangeError</c>.</summary>
    internal const long MaxConsumedBytes = 0x7FFF_FFC7;

    private ReadableStream? _stream;
    private bool _consumedFromBytes;

    /// <summary>A body over bytes the caller will not change.</summary>
    internal FetchBody(byte[] bytes)
    {
        Bytes = bytes;
        Length = bytes.Length;
    }

    /// <summary>A body over a stream; its length is unknown unless given.</summary>
    internal FetchBody(ReadableStream stream, long? length = null)
    {
        _stream = stream;
        Length = length;
    }

    /// <summary>The source bytes, or null for a body that only exists as a stream. A request body with source bytes can be sent again after a redirect.</summary>
    internal byte[]? Bytes { get; private set; }

    /// <summary>The length in bytes when known.</summary>
    internal long? Length { get; }

    /// <summary>The body's stream, created on first use for a body made from bytes.</summary>
    internal ReadableStream Stream => _stream ??= StreamAdapters.FromStream(new MemoryStream(Bytes ?? [], writable: false));

    /// <summary>True when the stream exists and has been read from or cancelled, or the bytes were consumed (Fetch "body is unusable", second half, and "disturbed").</summary>
    internal bool IsDisturbed => _consumedFromBytes || (_stream is not null && _stream.Disturbed);

    /// <summary>True when the stream is locked to a reader.</summary>
    internal bool IsLocked => _stream is not null && _stream.Locked;

    /// <summary>Fetch "body is unusable": disturbed or locked.</summary>
    internal bool IsUnusable => IsDisturbed || IsLocked;

    /// <summary>Marks the body as taken, as the body of a request passed to another <c>Request</c> is (the stream is transferred).</summary>
    internal FetchBody Transfer()
    {
        FetchBody moved = Bytes is not null && _stream is null ? new FetchBody(Bytes) : new FetchBody(Stream, Length) { Bytes = Bytes };
        if (_stream is null)
        {
            _consumedFromBytes = true;
        }
        else
        {
            _stream.Disturbed = true;
        }

        return moved;
    }

    /// <summary>Fetch "clone a body": byte-backed bodies share their immutable bytes; a stream-backed body is teed.</summary>
    internal FetchBody Clone()
    {
        if (Bytes is not null && _stream is null)
        {
            return new FetchBody(Bytes);
        }

        IReadOnlyList<ReadableStream> branches = Stream.Tee();
        _stream = branches[0];
        return new FetchBody(branches[1], Length) { Bytes = Bytes };
    }

    /// <summary>
    /// Fetch "consume body" step "fully read" (§5.? "package data" input): reads every chunk and returns the bytes. A body that is unusable
    /// is a <c>TypeError</c>. Cancelling the wait does not cancel the read.
    /// </summary>
    internal async Task<byte[]> ReadAllAsync()
    {
        if (IsDisturbed)
        {
            throw WebErrors.TypeError("body stream already read");
        }

        if (IsLocked)
        {
            throw WebErrors.TypeError("body stream is locked");
        }

        if (_stream is null)
        {
            _consumedFromBytes = true;
            return Bytes ?? [];
        }

        WebContext context = WebContext.Current;
        ReadableStreamDefaultReader reader = new(_stream);
        using MemoryStream buffer = new();
        while (true)
        {
            ReadableStreamReadResult result = await context.ReadOnLoop(reader).ConfigureAwait(false);
            if (result.Done == true)
            {
                break;
            }

            // Script chunks arrive as script values; this continuation is a loop task, where they can be read.
            ReadOnlyMemory<byte> chunk = BufferSources.ToMemory(result.Value, "The body stream");
            if (buffer.Length + chunk.Length > MaxConsumedBytes)
            {
                throw WebErrors.RangeError("The body is too large to read into memory");
            }

            buffer.Write(chunk.Span);
        }

        return buffer.ToArray();
    }

    /// <summary>Marks the body as consumed (used when a response is replaced by its in-memory bytes).</summary>
    internal void SetBytes(byte[] bytes) => Bytes = bytes;

    // ---- extracting a body from a body init -----------------------------------------------------------------------------------

    /// <summary>
    /// Fetch "extract a body" (§5.? "extract"): turns a <c>BodyInit</c> into a body and the <c>Content-Type</c> it implies (or null).
    /// Accepts strings, <see cref="URLSearchParams"/>, <see cref="Blob"/>, <see cref="FormData"/>, <see cref="ReadableStream"/> and
    /// byte buffers (byte arrays, <see cref="Memory{T}"/> of byte, <see cref="ArraySegment{T}"/>).
    /// </summary>
    /// <exception cref="ArgumentException">A <c>TypeError</c> for an unsupported type, or a stream that is locked or already read.</exception>
    internal static FetchBody Extract(object init, out string? contentType, bool keepalive = false)
    {
        switch (init)
        {
            case ReadableStream stream:
                if (keepalive)
                {
                    throw WebErrors.TypeError("A request with a stream body cannot have keepalive");
                }

                if (stream.Disturbed || stream.Locked)
                {
                    throw WebErrors.TypeError("The body stream is locked or already read");
                }

                contentType = null;
                return new FetchBody(stream);
            case string s:
                contentType = "text/plain;charset=UTF-8";
                return new FetchBody(new UTF8Encoding(false).GetBytes(Url.PercentEncoding.ScrubSurrogates(s)));
            case URLSearchParams p:
                contentType = "application/x-www-form-urlencoded;charset=UTF-8";
                return new FetchBody(new UTF8Encoding(false).GetBytes(p.ToString()));
            case Blob blob:
                contentType = blob.Type.Length == 0 ? null : blob.Type;
                return new FetchBody(blob.Bytes_.ToArray());
            case FormData form:
                {
                    string boundary = "----formdata-onewebruntime-" + Guid.NewGuid().ToString("N");
                    contentType = "multipart/form-data; boundary=" + boundary;
                    return new FetchBody(Multipart.Serialize(form, boundary));
                }

            case Dom.Document document:
            {
                bool html = document.ContentType == "text/html";
                contentType = (html ? "text/html" : "application/xml") + ";charset=UTF-8";
                string markup = html ? document.DocumentElement?.OuterHTML ?? string.Empty : new Html.XMLSerializer().SerializeToString(document);
                return new FetchBody(new UTF8Encoding(false).GetBytes(Url.PercentEncoding.ScrubSurrogates(markup)));
            }

            // Any other script object is the USVString member of the union (Web IDL): its string conversion is the body.
            case OneEcma.JsValue value when Hosting.ScriptingContext.Current is { } script && !Bindings.Buffers.TryBytes(script.Realm, value, out _):
                return Extract(script.Realm.Js.Call(script.Realm.StringFunction, OneEcma.JsValue.Undefined, value).AsString, out contentType, keepalive);

            default:
                contentType = null;
                try
                {
                    return new FetchBody(BufferSources.ToMemory(init, "Body").ToArray());
                }
                catch (ArgumentException)
                {
                    throw WebErrors.TypeError("The body must be a string, a Blob, an ArrayBuffer or view, a FormData, a URLSearchParams or a ReadableStream, not " + init.GetType().Name);
                }
        }
    }
}

/// <summary>The <c>multipart/form-data</c> encoding and parsing of Fetch and the HTML form submission (RFC 7578 as HTML §4.10.21.8 uses it).</summary>
internal static class Multipart
{
    /// <summary>The most parts parsed from one body; a bound on untrusted input.</summary>
    internal const int MaxParts = 100_000;

    /// <summary>Encodes the entries (HTML "multipart/form-data encoding algorithm"): string values with newlines as CRLF, names and file names with <c>"</c>, CR and LF percent-escaped.</summary>
    internal static byte[] Serialize(FormData form, string boundary, WebEncoding? encoding = null)
    {
        using MemoryStream output = new();
        void Text(string s) => output.Write(Encoders.Encode(s, encoding));

        // Names and file names are escaped after they are encoded: a byte of a two-byte character is escaped like any other.
        void Quoted(string s)
        {
            foreach (byte b in Encoders.Encode(s, encoding))
            {
                if (b is (byte)'\n' or (byte)'\r' or (byte)'"')
                {
                    output.Write(b == '\n' ? "%0A"u8 : b == '\r' ? "%0D"u8 : "%22"u8);
                }
                else
                {
                    output.WriteByte(b);
                }
            }
        }
        foreach (KeyValuePair<string, Union<File, string>> entry in form)
        {
            Text("--" + boundary + "\r\n");
            Text("Content-Disposition: form-data; name=\"");
            Quoted(NormalizeNewlines(entry.Key));
            Text("\"");
            if (entry.Value.Is1)
            {
                File file = entry.Value.As1();
                Text("; filename=\"");
                Quoted(file.Name);
                Text("\"\r\n");
                Text("Content-Type: " + (file.Type.Length == 0 ? "application/octet-stream" : file.Type) + "\r\n\r\n");
                output.Write(file.Bytes_.Span);
            }
            else
            {
                Text("\r\n\r\n" + NormalizeNewlines(entry.Value.As2()));
            }

            Text("\r\n");
        }

        Text("--" + boundary + "--\r\n");
        return output.ToArray();
    }

    private static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);

    /// <summary>
    /// Fetch "multipart/form-data parser" (§5.?): parses a body into entries. Returns null when the body is not well-formed
    /// (no opening boundary, a part without a <c>name</c>, a missing closing boundary).
    /// </summary>
    internal static FormData? Parse(ReadOnlySpan<byte> body, string boundary)
    {
        if (boundary.Length == 0 || boundary.Length > 200)
        {
            return null;
        }

        byte[] delimiter = new UTF8Encoding(false).GetBytes("--" + boundary);
        FormData result = new();
        int pos = body.IndexOf(delimiter);
        if (pos < 0)
        {
            return null;
        }

        int parts = 0;
        while (true)
        {
            pos += delimiter.Length;
            if (body.Length >= pos + 2 && body[pos] == '-' && body[pos + 1] == '-')
            {
                return result;
            }

            // Transport padding then CRLF.
            while (pos < body.Length && body[pos] is (byte)' ' or (byte)'\t')
            {
                pos++;
            }

            if (body.Length < pos + 2 || body[pos] != '\r' || body[pos + 1] != '\n')
            {
                return null;
            }

            pos += 2;
            if (++parts > MaxParts)
            {
                return null;
            }

            int headerLength;
            int skip;
            if (body[pos..].StartsWith("\r\n"u8))
            {
                headerLength = 0;
                skip = 2;
            }
            else
            {
                int e = body[pos..].IndexOf("\r\n\r\n"u8);
                if (e < 0)
                {
                    return null;
                }

                headerLength = e;
                skip = e + 4;
            }

            string? name = null;
            string? fileName = null;
            string contentType = "";
            foreach (string line in new UTF8Encoding(false).GetString(body.Slice(pos, headerLength)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = line.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0)
                {
                    return null;
                }

                string headerName = line[..colon].ToLowerInvariant();
                string headerValue = line[(colon + 1)..].Trim(' ', '\t');
                if (headerName == "content-disposition")
                {
                    name = DispositionParameter(headerValue, "name");
                    fileName = DispositionParameter(headerValue, "filename");
                }
                else if (headerName == "content-type")
                {
                    contentType = headerValue;
                }
            }

            pos += skip;
            if (pos > body.Length)
            {
                return null;
            }

            byte[] closing = new UTF8Encoding(false).GetBytes("\r\n--" + boundary);
            int next = body[pos..].IndexOf(closing);
            if (next < 0 || name is null)
            {
                return null;
            }

            ReadOnlySpan<byte> value = body.Slice(pos, next);
            if (fileName is not null)
            {
                MimeType? mime = MimeType.Parse(contentType);
                File file = new(new BlobBytes(value.ToArray(), 0, value.Length), fileName, mime?.ToString() ?? "", 0);
                result.Append(name, file, fileName);
            }
            else
            {
                result.Append(name, new UTF8Encoding(false, false).GetString(value));
            }

            pos += next + 2;
        }
    }

    // The value of a Content-Disposition parameter, un-escaping the %22, %0D and %0A browsers use.
    private static string? DispositionParameter(string header, string parameter)
    {
        string key = parameter + "=\"";
        int search = 0;
        while (true)
        {
            int at = header.IndexOf(key, search, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                return null;
            }

            if (at == 0 || header[at - 1] is ' ' or ';')
            {
                int end = header.IndexOf('"', at + key.Length);
                if (end < 0)
                {
                    return null;
                }

                return header[(at + key.Length)..end].Replace("%22", "\"", StringComparison.Ordinal).Replace("%0D", "\r", StringComparison.Ordinal).Replace("%0A", "\n", StringComparison.Ordinal);
            }

            search = at + key.Length;
        }
    }
}
