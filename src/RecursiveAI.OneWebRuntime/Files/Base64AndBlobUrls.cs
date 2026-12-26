using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Files;

/// <summary>Base64 as the platform defines it: the forgiving-base64 decode of the Infra Standard and the HTML <c>btoa</c>/<c>atob</c> byte-string wrappers.</summary>
internal static class Base64
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

    /// <summary>The base64 encoding of bytes (RFC 4648 §4, with padding).</summary>
    internal static string Encode(ReadOnlySpan<byte> data) => Convert.ToBase64String(data);

    /// <summary>
    /// Forgiving-base64 decode (Infra Standard): ASCII whitespace is removed, one or two trailing equals signs are dropped when the length
    /// is a multiple of four, and anything else outside the alphabet, or a length of 1 mod 4, fails. Returns null on failure.
    /// </summary>
    internal static byte[]? ForgivingDecode(string input)
    {
        StringBuilder sb = new(input.Length);
        foreach (char c in input)
        {
            if (c is not (' ' or '\t' or '\n' or '\f' or '\r'))
            {
                sb.Append(c);
            }
        }

        if (sb.Length % 4 == 0)
        {
            if (sb.Length > 0 && sb[^1] == '=')
            {
                sb.Length--;
                if (sb.Length > 0 && sb[^1] == '=')
                {
                    sb.Length--;
                }
            }
        }

        if (sb.Length % 4 == 1)
        {
            return null;
        }

        List<byte> output = new(sb.Length * 3 / 4);
        int buffer = 0;
        int bits = 0;
        for (int i = 0; i < sb.Length; i++)
        {
            int v = Alphabet.IndexOf(sb[i]);
            if (v < 0 || sb[i] > 0x7F)
            {
                return null;
            }

            buffer = (buffer << 6) | v;
            bits += 6;
            if (bits >= 8)
            {
                bits -= 8;
                output.Add((byte)((buffer >> bits) & 0xFF));
                buffer &= (1 << bits) - 1;
            }
        }

        return output.ToArray();
    }

    /// <summary>HTML <c>btoa</c>: every code unit must be at most U+00FF, else an InvalidCharacterError.</summary>
    internal static string Btoa(string data)
    {
        byte[] bytes = new byte[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] > 0xFF)
            {
                throw WebErrors.Dom("btoa: the string contains characters outside of the Latin1 range", "InvalidCharacterError");
            }

            bytes[i] = (byte)data[i];
        }

        return Encode(bytes);
    }

    /// <summary>HTML <c>atob</c>: forgiving-base64 decode, each byte becoming one code unit; failure is an InvalidCharacterError.</summary>
    internal static string Atob(string data)
    {
        byte[]? bytes = ForgivingDecode(data);
        if (bytes is null)
        {
            throw WebErrors.Dom("atob: the string to be decoded is not correctly encoded", "InvalidCharacterError");
        }

        return string.Create(bytes.Length, bytes, static (span, b) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = (char)b[i];
            }
        });
    }
}

/// <summary>
/// The blob URL store of a settings object (File API §8.3): <c>blob:</c> URLs created by <c>URL.createObjectURL</c>, the blob each stands
/// for, and the entries <c>URL.revokeObjectURL</c> removes. Threading: event-loop thread only.
/// </summary>
internal sealed class BlobUrlStore
{
    private readonly Dictionary<string, Blob> _entries = [];
    // Read when a URL is made: a sandbox in the response's policy makes the origin opaque after the environment has been set up.
    private readonly Func<string> _origin;

    internal BlobUrlStore(Func<string> origin) => _origin = origin;

    /// <summary>Generates a blob URL for the blob and stores it (§8.3.1 "generate a new blob URL"): <c>blob:</c> + origin + "/" + a random UUID.</summary>
    internal string Create(Blob blob)
    {
        string url = "blob:" + _origin() + "/" + Guid.NewGuid().ToString("D");
        _entries[url] = blob;
        return url;
    }

    /// <summary>Revokes a URL (§8.3.2): parses it, and removes the entry when it is a blob URL of this store. Other input is ignored.</summary>
    private readonly Dictionary<string, Media.MediaSource> _mediaSources = [];

    internal string Create(Media.MediaSource source)
    {
        string url = "blob:" + _origin() + "/" + Guid.NewGuid().ToString("D");
        _mediaSources[url] = source;
        return url;
    }

    internal Media.MediaSource? ResolveMediaSource(string url)
    {
        Url.UrlRecord? parsed = Url.UrlParser.Parse(url, null);
        return parsed is { Scheme: "blob" } ? _mediaSources.GetValueOrDefault(parsed.Serialize(excludeFragment: true)) : null;
    }

    internal void Revoke(string url)
    {
        Url.UrlRecord? parsed = Url.UrlParser.Parse(url, null);
        if (parsed is null || parsed.Scheme != "blob")
        {
            return;
        }

        // Entries are keyed by the serialization without a fragment.
        _entries.Remove(parsed.Serialize(excludeFragment: true));
        _mediaSources.Remove(parsed.Serialize(excludeFragment: true));
    }

    /// <summary>Finds the blob for a URL, ignoring its fragment; null when it was never created or was revoked.</summary>
    internal Blob? Resolve(string url)
    {
        Url.UrlRecord? parsed = Url.UrlParser.Parse(url, null);
        if (parsed is null || parsed.Scheme != "blob")
        {
            return null;
        }

        return _entries.GetValueOrDefault(parsed.Serialize(excludeFragment: true));
    }
}

/// <summary>
/// An <see cref="Host.IResourceResolver"/> that answers <c>blob:</c> requests from a <see cref="BlobUrlStore"/> and passes everything
/// else to the host's resolver, so fetch and script loading reach blob URLs through the same seam as the network.
/// </summary>
internal sealed class BlobUrlResolver(BlobUrlStore store, Host.IResourceResolver inner) : Host.IResourceResolver
{
    public System.Threading.Tasks.ValueTask<Host.ResourceResponse> FetchAsync(Host.ResourceRequest request, System.Threading.CancellationToken cancellationToken)
    {
        if (request.Url.Scheme != "blob")
        {
            return inner.FetchAsync(request, cancellationToken);
        }

        Blob? blob = store.Resolve(request.Url.AbsoluteUri);
        if (blob is null || request.Method != "GET")
        {
            throw new Host.ResourceResolverException("blob: URL is not available: " + request.Url.AbsoluteUri);
        }

        Host.ResourceResponse response = new(200, new BlobStream(blob.Bytes_))
        {
            StatusText = "OK",
            FinalUrl = request.Url,
            Headers =
            [
                new KeyValuePair<string, string>("Content-Type", blob.Type),
                new KeyValuePair<string, string>("Content-Length", blob.Bytes_.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ],
        };
        return new System.Threading.Tasks.ValueTask<Host.ResourceResponse>(response);
    }

    public System.Threading.Tasks.ValueTask<Host.IWebSocketChannel> ConnectWebSocketAsync(
        Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, System.Threading.CancellationToken cancellationToken) =>
        inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);
}

/// <summary>A read-only seekable <see cref="System.IO.Stream"/> over blob bytes.</summary>
internal sealed class BlobStream(BlobBytes bytes) : System.IO.Stream
{
    private int _position;

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => bytes.Length;

    public override long Position
    {
        get => _position;
        set => _position = (int)Math.Clamp(value, 0, bytes.Length);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    // The bytes are here: Stream's default would do the copy on a thread-pool thread, which a host running the loop until it is idle
    // cannot see on a busy machine.
    public override System.Threading.Tasks.ValueTask<int> ReadAsync(Memory<byte> buffer, System.Threading.CancellationToken cancellationToken = default) =>
        cancellationToken.IsCancellationRequested
            ? System.Threading.Tasks.ValueTask.FromCanceled<int>(cancellationToken)
            : new(Read(buffer.Span));

    public override int Read(Span<byte> buffer)
    {
        int n = Math.Min(buffer.Length, bytes.Length - _position);
        bytes.Span.Slice(_position, n).CopyTo(buffer);
        _position += n;
        return n;
    }

    public override long Seek(long offset, System.IO.SeekOrigin origin)
    {
        Position = origin switch
        {
            System.IO.SeekOrigin.Begin => offset,
            System.IO.SeekOrigin.Current => _position + offset,
            _ => bytes.Length + offset,
        };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
