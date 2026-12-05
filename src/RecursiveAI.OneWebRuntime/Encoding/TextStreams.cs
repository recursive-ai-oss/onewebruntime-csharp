using System;
using System.Text;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Streams;

namespace RecursiveAI.OneWebRuntime.Encoding;

/// <summary>Behaviour of <c>TextDecoderStream</c> (Encoding Standard §9.3), a transform of byte chunks to strings.</summary>
public partial class TextDecoderStream
{
    private TransformStream _transform = null!;
    private TextDecoder _decoder = null!;

    private partial void Construct(string label, TextDecoderOptions? options)
    {
        // The constructor steps validate the label and options exactly as TextDecoder does.
        _decoder = new TextDecoder(label, options);
        TextDecoder decoder = _decoder;
        _transform = new TransformStream(
            new Transformer
            {
                Transform = (chunk, controller) =>
                {
                    string text = decoder.Decode(chunk, new TextDecodeOptions { Stream = true });
                    if (text.Length > 0)
                    {
                        controller.Enqueue(text);
                    }

                    return Task.CompletedTask;
                },
                Flush = controller =>
                {
                    string text = decoder.Decode(null, new TextDecodeOptions { Stream = false });
                    if (text.Length > 0)
                    {
                        controller.Enqueue(text);
                    }

                    return Task.CompletedTask;
                },
            },
            null,
            null);
    }

    /// <summary>The name of the encoding.</summary>
    public virtual partial string Encoding => _decoder.Encoding;

    /// <summary>Whether a decoding error faults the stream.</summary>
    public virtual partial bool Fatal => _decoder.Fatal;

    /// <summary>Whether a leading byte order mark is kept.</summary>
    public virtual partial bool IgnoreBOM => _decoder.IgnoreBOM;

    /// <summary>The readable side: strings.</summary>
    public virtual partial ReadableStream Readable => _transform.Readable;

    /// <summary>The writable side: bytes.</summary>
    public virtual partial WritableStream Writable => _transform.Writable;
}

/// <summary>Behaviour of <c>TextEncoderStream</c> (Encoding Standard §9.2), a transform of strings to UTF-8 bytes.</summary>
public partial class TextEncoderStream
{
    private TransformStream _transform = null!;

    // The high surrogate that ended the previous chunk and waits for its pair, or -1.
    private int _pendingHighSurrogate = -1;

    private partial void Construct()
    {
        _transform = new TransformStream(
            new Transformer
            {
                Transform = (chunk, controller) =>
                {
                    string text = chunk is string s ? s : Convert.ToString(chunk, System.Globalization.CultureInfo.InvariantCulture) ?? "undefined";
                    byte[] bytes = EncodeChunk(text, flush: false);
                    if (bytes.Length > 0)
                    {
                        controller.Enqueue(new ByteView(bytes, 0, bytes.Length));
                    }

                    return Task.CompletedTask;
                },
                Flush = controller =>
                {
                    if (_pendingHighSurrogate != -1)
                    {
                        _pendingHighSurrogate = -1;
                        byte[] replacement = [0xEF, 0xBF, 0xBD];
                        controller.Enqueue(new ByteView(replacement, 0, 3));
                    }

                    return Task.CompletedTask;
                },
            },
            null,
            null);
    }

    // Encoding Standard §9.2 "encode and enqueue a chunk": a trailing high surrogate is held back, and a lone surrogate becomes U+FFFD.
    private byte[] EncodeChunk(string text, bool flush)
    {
        _ = flush;
        StringBuilder sb = new(text.Length + 1);
        if (_pendingHighSurrogate != -1)
        {
            sb.Append((char)_pendingHighSurrogate);
            _pendingHighSurrogate = -1;
        }

        sb.Append(text);
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1]))
        {
            _pendingHighSurrogate = sb[^1];
            sb.Length--;
        }

        return System.Text.Encoding.UTF8.GetBytes(Url.PercentEncoding.ScrubSurrogates(sb.ToString()));
    }

    /// <summary>Always <c>utf-8</c>.</summary>
    public virtual partial string Encoding => "utf-8";

    /// <summary>The readable side: bytes.</summary>
    public virtual partial ReadableStream Readable => _transform.Readable;

    /// <summary>The writable side: strings.</summary>
    public virtual partial WritableStream Writable => _transform.Writable;
}
