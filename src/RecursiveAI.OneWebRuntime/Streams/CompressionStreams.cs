using System;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Encoding;

namespace RecursiveAI.OneWebRuntime.Streams;

// Compression Standard: transforms over the base library's codecs. "deflate" is the zlib format, "deflate-raw" bare DEFLATE.

/// <summary><c>CompressionStream</c> (Compression Standard §5): chunks of bytes in, compressed bytes out.</summary>
public partial class CompressionStream
{
    private TransformStream _transform = null!;

    private partial void Construct(CompressionFormat format)
    {
        var output = new MemoryStream();
        Stream codec = format switch
        {
            CompressionFormat.Gzip => new GZipStream(output, CompressionMode.Compress, leaveOpen: true),
            CompressionFormat.Deflate => new ZLibStream(output, CompressionMode.Compress, leaveOpen: true),
            CompressionFormat.DeflateRaw => new DeflateStream(output, CompressionMode.Compress, leaveOpen: true),
            _ => new BrotliStream(output, CompressionMode.Compress, leaveOpen: true),
        };
        _transform = new TransformStream(
            new Transformer
            {
                Transform = (chunk, controller) =>
                {
                    codec.Write(BufferSources.ToMemory(chunk, "CompressionStream").Span);
                    Codecs.Drain(output, controller);
                    return Task.CompletedTask;
                },
                Flush = controller =>
                {
                    codec.Dispose();
                    Codecs.Drain(output, controller);
                    return Task.CompletedTask;
                },
            },
            null,
            null);
    }

    /// <summary>The readable side: compressed bytes.</summary>
    public virtual partial ReadableStream Readable => _transform.Readable;

    /// <summary>The writable side.</summary>
    public virtual partial WritableStream Writable => _transform.Writable;
}

/// <summary>
/// <c>DecompressionStream</c> (Compression Standard §6). The input is collected and decompressed when the writable side closes, so no
/// output arrives earlier. Input is limited to 64 MiB and output to 256 MiB.
/// </summary>
public partial class DecompressionStream
{
    private const int MaxInput = 64 * 1024 * 1024;
    private const int MaxOutput = 256 * 1024 * 1024;

    private TransformStream _transform = null!;

    private partial void Construct(CompressionFormat format)
    {
        var input = new MemoryStream();
        _transform = new TransformStream(
            new Transformer
            {
                Transform = (chunk, controller) =>
                {
                    ReadOnlyMemory<byte> bytes = BufferSources.ToMemory(chunk, "DecompressionStream");
                    if (input.Length + bytes.Length > MaxInput)
                    {
                        throw WebErrors.TypeError("The compressed data is too large.");
                    }
                    input.Write(bytes.Span);
                    return Task.CompletedTask;
                },
                Flush = controller =>
                {
                    Codecs.Decompress(format, input, controller, MaxOutput);
                    return Task.CompletedTask;
                },
            },
            null,
            null);
    }

    /// <summary>The readable side: decompressed bytes.</summary>
    public virtual partial ReadableStream Readable => _transform.Readable;

    /// <summary>The writable side: compressed bytes.</summary>
    public virtual partial WritableStream Writable => _transform.Writable;
}

internal static class Codecs
{
    internal static void Drain(MemoryStream output, TransformStreamDefaultController controller)
    {
        if (output.Length > 0)
        {
            byte[] bytes = output.ToArray();
            output.SetLength(0);
            controller.Enqueue(new ByteView(bytes, 0, bytes.Length));
        }
    }

    internal static void Decompress(CompressionFormat format, MemoryStream input, TransformStreamDefaultController controller, long limit)
    {
        input.Position = 0;
        using Stream codec = format switch
        {
            CompressionFormat.Gzip => new GZipStream(input, CompressionMode.Decompress),
            CompressionFormat.Deflate => new ZLibStream(input, CompressionMode.Decompress),
            CompressionFormat.DeflateRaw => new DeflateStream(input, CompressionMode.Decompress),
            _ => new BrotliStream(input, CompressionMode.Decompress),
        };
        var buffer = new byte[64 * 1024];
        long total = 0;
        try
        {
            for (int read; (read = codec.Read(buffer)) > 0;)
            {
                total += read;
                if (total > limit)
                {
                    throw WebErrors.TypeError("The decompressed data is too large.");
                }
                byte[] chunk = buffer.AsSpan(0, read).ToArray();
                controller.Enqueue(new ByteView(chunk, 0, read));
            }
        }
        catch (InvalidDataException e)
        {
            throw WebErrors.TypeError("The compressed data is not valid: " + e.Message);
        }
        if (total == 0 && input.Length == 0)
        {
            throw WebErrors.TypeError("The compressed data is incomplete.");
        }
    }
}
