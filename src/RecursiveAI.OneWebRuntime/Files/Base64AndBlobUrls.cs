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
/// for, and the entries <c>URL.revokeObjectURL</c> removes. The stores of one host's documents and workers see each other's entries where
/// the storage keys are the same, so a URL belongs to the origin that made it. Threading: event-loop thread only, but for the entries
/// another environment looks up.
/// </summary>
internal sealed class BlobUrlStore
{
    // By URL, with the storage key the maker had then. Locked: other environments of the host read it, a worker's on its own thread.
    private readonly Dictionary<string, (Blob Blob, string Key)> _entries = [];
    private readonly string _origin;
    private BlobUrlPeers? _peers;
    private Func<string>? _key;

    internal BlobUrlStore(string origin) => _origin = origin;

    /// <summary>Makes this store one of the host's: <paramref name="key"/> gives the storage key of its environment as of now.</summary>
    internal void Join(BlobUrlPeers peers, Func<string> key)
    {
        _peers = peers;
        _key = key;
        peers.Add(this);
    }

    /// <summary>The environment is gone (File API, "unloading document cleanup steps"): its URLs name nothing any more.</summary>
    internal void Close()
    {
        _peers?.Remove(this);
        lock (_entries)
        {
            _entries.Clear();
        }

        _mediaSources.Clear();
    }

    /// <summary>Generates a blob URL for the blob and stores it (§8.3.1 "generate a new blob URL"): <c>blob:</c> + origin + "/" + a random UUID.</summary>
    internal string Create(Blob blob)
    {
        string url = "blob:" + _origin + "/" + Guid.NewGuid().ToString("D");
        string key = _key?.Invoke() ?? _origin;
        lock (_entries)
        {
            _entries[url] = (blob, key);
        }

        return url;
    }

    /// <summary>Revokes a URL (§8.3.2): parses it, and removes the entry when it is a blob URL of this store. Other input is ignored.</summary>
    private readonly Dictionary<string, Media.MediaSource> _mediaSources = [];

    internal string Create(Media.MediaSource source)
    {
        string url = "blob:" + _origin + "/" + Guid.NewGuid().ToString("D");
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
        string bare = parsed.Serialize(excludeFragment: true);
        _mediaSources.Remove(bare);
        bool own;
        lock (_entries)
        {
            own = _entries.Remove(bare);
        }

        if (!own && _key is not null)
        {
            _peers!.Revoke(bare, _key());
        }
    }

    /// <summary>Finds the blob for a URL, ignoring its fragment; null when it was never created or was revoked.</summary>
    internal Blob? Resolve(string url)
    {
        Url.UrlRecord? parsed = Url.UrlParser.Parse(url, null);
        if (parsed is null || parsed.Scheme != "blob")
        {
            return null;
        }

        string bare = parsed.Serialize(excludeFragment: true);
        lock (_entries)
        {
            if (_entries.TryGetValue(bare, out (Blob Blob, string Key) own))
            {
                return own.Blob;
            }
        }

        return _key is null ? null : _peers!.Find(bare, _key());
    }

    // Another environment's look at this store: only what its storage key made.
    internal Blob? Lend(string bare, string key)
    {
        lock (_entries)
        {
            return _entries.TryGetValue(bare, out (Blob Blob, string Key) entry) && entry.Key == key ? entry.Blob : null;
        }
    }

    internal bool RevokeFor(string bare, string key)
    {
        lock (_entries)
        {
            return Lend(bare, key) is not null && _entries.Remove(bare);
        }
    }
}

/// <summary>
/// The blob URL stores of one host's documents and workers. They are held weakly: a store lives as long as its environment does.
/// Threading: any thread.
/// </summary>
internal sealed class BlobUrlPeers
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Host.IStorageResolver, BlobUrlPeers> s_hosts = new();

    private readonly List<WeakReference<BlobUrlStore>> _stores = [];

    /// <summary>Shared by whatever shares the host's storage, as broadcast channels are.</summary>
    internal static BlobUrlPeers Of(Host.IStorageResolver storage) => s_hosts.GetValue(storage, static _ => new BlobUrlPeers());

    internal void Add(BlobUrlStore store)
    {
        lock (_stores)
        {
            _stores.RemoveAll(static r => !r.TryGetTarget(out _));
            _stores.Add(new WeakReference<BlobUrlStore>(store));
        }
    }

    internal void Remove(BlobUrlStore store)
    {
        lock (_stores)
        {
            _stores.RemoveAll(r => !r.TryGetTarget(out BlobUrlStore? held) || ReferenceEquals(held, store));
        }
    }

    internal Blob? Find(string url, string key)
    {
        lock (_stores)
        {
            foreach (WeakReference<BlobUrlStore> r in _stores)
            {
                if (r.TryGetTarget(out BlobUrlStore? store) && store.Lend(url, key) is { } blob)
                {
                    return blob;
                }
            }
        }

        return null;
    }

    internal void Revoke(string url, string key)
    {
        lock (_stores)
        {
            foreach (WeakReference<BlobUrlStore> r in _stores)
            {
                if (r.TryGetTarget(out BlobUrlStore? store) && store.RevokeFor(url, key))
                {
                    return;
                }
            }
        }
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
