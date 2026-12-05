using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Files;

/// <summary>
/// An immutable run of bytes a <see cref="Blob"/> stands for (File API §3.1 "snapshot state"). Slices share the backing array, so
/// slicing copies nothing.
/// </summary>
internal sealed class BlobBytes
{
    private readonly byte[] _array;
    private readonly int _offset;

    internal static BlobBytes Empty { get; } = new([], 0, 0);

    internal BlobBytes(byte[] array, int offset, int length)
    {
        _array = array;
        _offset = offset;
        Length = length;
    }

    /// <summary>The number of bytes.</summary>
    internal int Length { get; }

    /// <summary>The bytes as a read-only span over the shared array.</summary>
    internal ReadOnlySpan<byte> Span => _array.AsSpan(_offset, Length);

    /// <summary>The bytes as read-only memory over the shared array.</summary>
    internal ReadOnlyMemory<byte> Memory => _array.AsMemory(_offset, Length);

    /// <summary>A sub-range sharing the same array.</summary>
    internal BlobBytes Slice(int start, int length) => new(_array, _offset + start, length);

    /// <summary>A copy of the bytes.</summary>
    internal byte[] ToArray() => Span.ToArray();
}

/// <summary>Behaviour of <c>Blob</c> (File API §3).</summary>
public partial class Blob
{
    private BlobBytes _bytes = BlobBytes.Empty;
    private string _type = "";

    /// <summary>Creates a blob over bytes the caller will not change (internal factory for the platform's own results).</summary>
    internal Blob(BlobBytes bytes, string type)
        : this(default(InheritanceToken))
    {
        _bytes = bytes;
        _type = NormalizeType(type);
    }

    /// <summary>Replaces the snapshot; for derived types constructing themselves.</summary>
    internal void SetBytes(BlobBytes bytes, string type)
    {
        _bytes = bytes;
        _type = NormalizeType(type);
    }

    /// <summary>The bytes of this blob.</summary>
    internal BlobBytes Bytes_ => _bytes;

    private partial void Construct(IReadOnlyList<object>? blobParts, BlobPropertyBag? options)
    {
        (_bytes, _type) = BuildFromParts(blobParts, options);
    }

    /// <summary>
    /// Processes blob parts (§3.1 constructor steps 1-3): a string is converted to UTF-8 (line endings first for
    /// <c>endings: "native"</c>), a <see cref="Blob"/> contributes its bytes, and byte memory (<c>byte[]</c>, <see cref="Memory{T}"/>
    /// or <see cref="ReadOnlyMemory{T}"/> of byte) is copied.
    /// </summary>
    internal static (BlobBytes Bytes, string Type) BuildFromParts(IReadOnlyList<object>? parts, BlobPropertyBag? options)
    {
        bool native = options is not null && options.Endings == EndingType.Native;
        MemoryStream ms = new();
        if (parts is not null)
        {
            foreach (object part in parts)
            {
                switch (part)
                {
                    case Blob b:
                        ms.Write(b._bytes.Span);
                        break;
                    case string s:
                        {
                            string text = PercentEncodingScrub(s);
                            if (native)
                            {
                                text = ConvertLineEndingsToNative(text);
                            }

                            ms.Write(System.Text.Encoding.UTF8.GetBytes(text));
                            break;
                        }

                    case byte[] a:
                        ms.Write(a);
                        break;
                    case Memory<byte> m:
                        ms.Write(m.Span);
                        break;
                    case ReadOnlyMemory<byte> rm:
                        ms.Write(rm.Span);
                        break;
                    case ArraySegment<byte> seg:
                        ms.Write(seg);
                        break;
                    case Streams.ByteView view:
                        ms.Write(view.Memory.Span);
                        break;
                    default:
                        throw WebErrors.TypeError("Blob: a blob part must be a string, a Blob or byte memory, not " + part.GetType().Name);
                }
            }
        }

        byte[] all = ms.ToArray();
        return (new BlobBytes(all, 0, all.Length), NormalizeType(options?.Type ?? ""));
    }

    private static string PercentEncodingScrub(string s) => Url.PercentEncoding.ScrubSurrogates(s);

    /// <summary>Replaces each \n, \r\n and \r with the platform's newline (§3.2 "convert line endings to native").</summary>
    internal static string ConvertLineEndingsToNative(string s)
    {
        string nl = Environment.NewLine;
        StringBuilder sb = new(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\r')
            {
                if (i + 1 < s.Length && s[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append(nl);
            }
            else if (s[i] == '\n')
            {
                sb.Append(nl);
            }
            else
            {
                sb.Append(s[i]);
            }
        }

        return sb.ToString();
    }

    /// <summary>The media type rule of §3.1: if any code point is outside U+0020 to U+007E the type is empty; else it is lower-cased.</summary>
    internal static string NormalizeType(string type)
    {
        foreach (char c in type)
        {
            if (c is < ' ' or > '~')
            {
                return "";
            }
        }

        return type.ToLowerInvariant();
    }

    /// <summary>The size in bytes.</summary>
    public virtual partial ulong Size => (ulong)_bytes.Length;

    /// <summary>The media type, lower case, or the empty string.</summary>
    public virtual partial string Type => _type;

    /// <summary>
    /// Slices (§3.1 <c>slice</c>): negative offsets count from the end, offsets clamp to the size, and the new blob shares the bytes.
    /// </summary>
    public virtual partial Blob Slice(long? start, long? end, string? contentType)
    {
        long size = _bytes.Length;
        long relativeStart = start is null ? 0 : start.Value < 0 ? Math.Max(size + start.Value, 0) : Math.Min(start.Value, size);
        long relativeEnd = end is null ? size : end.Value < 0 ? Math.Max(size + end.Value, 0) : Math.Min(end.Value, size);
        int span = (int)Math.Max(relativeEnd - relativeStart, 0);
        return new Blob(_bytes.Slice((int)relativeStart, span), contentType ?? "");
    }

    /// <summary>Reads the bytes as UTF-8, removing a leading byte order mark (§3.1 <c>text</c>).</summary>
    public virtual partial Task<string> Text() => Complete(() => Encoding.WebEncoding.Utf8Decode(_bytes.Span));

    /// <summary>A copy of the bytes (§3.1 <c>arrayBuffer</c>).</summary>
    public virtual partial Task<Memory<byte>> ArrayBuffer() => Complete(() => (Memory<byte>)_bytes.ToArray());

    /// <summary>A copy of the bytes (§3.1 <c>bytes</c>).</summary>
    public virtual partial Task<Memory<byte>> Bytes() => Complete(() => (Memory<byte>)_bytes.ToArray());

    /// <summary>A byte stream over the blob's bytes (§3.1 <c>stream</c>).</summary>
    public virtual partial Streams.ReadableStream Stream() => Streams.StreamAdapters.FromStream(new BlobStream(_bytes));

    /// <summary>The bytes decoded as UTF-8 and delivered as a stream of strings (File API §3.1 <c>textStream</c>: the byte stream piped through a UTF-8 <see cref="Encoding.TextDecoderStream"/>).</summary>
    public virtual partial Streams.ReadableStream TextStream()
    {
        Encoding.TextDecoderStream decoder = new("utf-8");
        return Stream().PipeThrough(new Streams.ReadableWritablePair { Readable = decoder.Readable, Writable = decoder.Writable });
    }

    private static Task<T> Complete<T>(Func<T> read)
    {
        // §3.1: the promise settles from a queued task on the file reading task source.
        // Completed inside a loop task, so continuations run there too: a script promise made from this task settles before the clock moves on.
        TaskCompletionSource<T> tcs = new(TaskCreationOptions.None);
        WebContext.Current.QueueTask(TaskSource.FileReading, () =>
        {
            try
            {
                tcs.SetResult(read());
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                tcs.SetException(e);
            }
        });
        return tcs.Task;
    }
}

/// <summary>Behaviour of <c>File</c> (File API §4).</summary>
public partial class File
{
    private string _name = "";
    private long _lastModified;

    /// <summary>Creates a file over bytes (internal factory, for FormData and form submission).</summary>
    /// <summary>The empty, nameless file of type <c>application/octet-stream</c> that stands for an empty file selection.</summary>
    internal static File CreateEmpty() => new(BlobBytes.Empty, string.Empty, "application/octet-stream", 0);

    internal File(BlobBytes bytes, string name, string type, long lastModified)
        : this()
    {
        SetBytes(bytes, type);
        _name = name;
        _lastModified = lastModified;
    }

    private partial void Construct(IReadOnlyList<object> fileBits, string fileName, FilePropertyBag? options)
    {
        (BlobBytes bytes, string type) = BuildFromParts(fileBits, options);
        SetBytes(bytes, type);
        // §4.1 step 1: "/" in the file name becomes ":" (the name is the one a user agent would have shown).
        _name = fileName.Replace('/', ':');
        _lastModified = options?.LastModified ?? WebContext.Current.Clock.UtcNow.ToUnixTimeMilliseconds();
    }

    /// <summary>The file name.</summary>
    public virtual partial string Name => _name;

    /// <summary>The last modified time in milliseconds since the Unix epoch.</summary>
    public virtual partial long LastModified => _lastModified;
}

/// <summary>Behaviour of <c>FileList</c> (File API §5).</summary>
public partial class FileList
{
    private readonly List<File> _files = [];

    internal FileList(IEnumerable<File> files)
        : this()
    {
        _files.AddRange(files);
    }

    /// <summary>The number of files.</summary>
    public virtual partial uint Length => (uint)_files.Count;

    /// <summary>The file at the index, or null.</summary>
    public virtual partial File? Item(uint index) => index < _files.Count ? _files[(int)index] : null;
}
