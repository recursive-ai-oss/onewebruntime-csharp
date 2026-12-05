using System;
using System.Collections.Generic;
using System.Text;

namespace RecursiveAI.OneWebRuntime.Encoding;

/// <summary>Converts the values the bindings and C# callers pass for a <c>BufferSource</c> into byte memory.</summary>
internal static class BufferSources
{
    /// <summary>The bytes of a byte array, <see cref="Memory{T}"/>, <see cref="ReadOnlyMemory{T}"/> or <see cref="ArraySegment{T}"/> of byte; a TypeError otherwise.</summary>
    internal static ReadOnlyMemory<byte> ToMemory(object? value, string member)
    {
        return value switch
        {
            byte[] a => a,
            Memory<byte> m => m,
            ReadOnlyMemory<byte> rm => rm,
            ArraySegment<byte> s => s,
            Streams.ByteView v => v.Memory,
            RecursiveAI.OneEcma.JsValue script when Hosting.ScriptingContext.Current is { } context && Bindings.Buffers.TryBytes(context.Realm, script, out byte[] bytes) => bytes,
            _ => throw WebErrors.TypeError(member + ": the argument must be an ArrayBuffer or an ArrayBufferView"),
        };
    }
}

/// <summary>Behaviour of <c>TextEncoder</c> (Encoding Standard §8.3): always UTF-8.</summary>
public partial class TextEncoder
{
    // The constructor has no steps; the generated signature is an instance method.
#pragma warning disable CA1822
    private partial void Construct()
#pragma warning restore CA1822
    {
    }

    /// <summary>Always <c>utf-8</c>.</summary>
    public virtual partial string Encoding => "utf-8";

    /// <summary>Encodes a string as UTF-8; lone surrogates become U+FFFD (the USVString conversion).</summary>
    public virtual partial Memory<byte> Encode(string input) => System.Text.Encoding.UTF8.GetBytes(Url.PercentEncoding.ScrubSurrogates(input));

    /// <summary>
    /// Encodes as much of <paramref name="source"/> as fits whole code points into <paramref name="destination"/>; reports the number of
    /// UTF-16 code units read and bytes written.
    /// </summary>
    public virtual partial TextEncoderEncodeIntoResult EncodeInto(string source, Memory<byte> destination)
    {
        Span<byte> dest = destination.Span;
        int read = 0;
        int written = 0;
        for (int i = 0; i < source.Length; i++)
        {
            int cp = source[i];
            int units = 1;
            if (char.IsHighSurrogate(source[i]) && i + 1 < source.Length && char.IsLowSurrogate(source[i + 1]))
            {
                cp = char.ConvertToUtf32(source[i], source[i + 1]);
                units = 2;
            }
            else if (char.IsSurrogate(source[i]))
            {
                cp = 0xFFFD;
            }

            int need = cp < 0x80 ? 1 : cp < 0x800 ? 2 : cp < 0x10000 ? 3 : 4;
            if (written + need > dest.Length)
            {
                break;
            }

            if (need == 1)
            {
                dest[written] = (byte)cp;
            }
            else if (need == 2)
            {
                dest[written] = (byte)(0xC0 | (cp >> 6));
                dest[written + 1] = (byte)(0x80 | (cp & 0x3F));
            }
            else if (need == 3)
            {
                dest[written] = (byte)(0xE0 | (cp >> 12));
                dest[written + 1] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                dest[written + 2] = (byte)(0x80 | (cp & 0x3F));
            }
            else
            {
                dest[written] = (byte)(0xF0 | (cp >> 18));
                dest[written + 1] = (byte)(0x80 | ((cp >> 12) & 0x3F));
                dest[written + 2] = (byte)(0x80 | ((cp >> 6) & 0x3F));
                dest[written + 3] = (byte)(0x80 | (cp & 0x3F));
            }

            written += need;
            read += units;
            i += units - 1;
        }

        return new TextEncoderEncodeIntoResult { Read = (ulong)read, Written = (ulong)written };
    }
}

/// <summary>Behaviour of <c>TextDecoder</c> (Encoding Standard §8.2).</summary>
public partial class TextDecoder
{
    private WebEncoding _encoding = WebEncoding.Utf8;
    private bool _fatal;
    private bool _ignoreBom;
    private EncodingDecoder? _decoder;
    private bool _bomSeen;
    private bool _doNotFlush;

    private partial void Construct(string label, TextDecoderOptions? options)
    {
        WebEncoding? enc = WebEncoding.ForLabel(label);
        if (enc is null || enc.Kind == "replacement")
        {
            throw WebErrors.RangeError("TextDecoder: the label \"" + label + "\" is not a supported encoding");
        }

        _encoding = enc;
        _fatal = options?.Fatal ?? false;
        _ignoreBom = options?.IgnoreBOM ?? false;
    }

    /// <summary>The name of the encoding, lower case (<c>encoding</c>).</summary>
    public virtual partial string Encoding => _encoding.Name.ToLowerInvariant();

    /// <summary>Whether a decoding error throws instead of producing U+FFFD.</summary>
    public virtual partial bool Fatal => _fatal;

    /// <summary>Whether a leading byte order mark is kept.</summary>
    public virtual partial bool IgnoreBOM => _ignoreBom;

    /// <summary>
    /// Decodes bytes (§8.2 <c>decode</c>). With <c>stream: true</c> an incomplete sequence at the end is kept for the next call; otherwise the
    /// decoder is reset after the call. A fatal decoder throws a TypeError at the first error and is reset.
    /// </summary>
    public virtual partial string Decode(object? input, TextDecodeOptions? options)
    {
        if (!_doNotFlush)
        {
            _decoder = _encoding.CreateDecoder();
            _bomSeen = false;
        }

        _decoder ??= _encoding.CreateDecoder();
        _doNotFlush = options?.Stream ?? false;
        ReadOnlyMemory<byte> bytes = input is null ? default : BufferSources.ToMemory(input, "TextDecoder.Decode");
        StringBuilder sb = new(bytes.Length);
        try
        {
            _decoder.Run(bytes.Span, !_doNotFlush, _fatal, sb);
        }
        catch (ArgumentException)
        {
            _decoder = null;
            _doNotFlush = false;
            throw;
        }

        string result = sb.ToString();
        if (_encoding.HasBom && !_ignoreBom && !_bomSeen && result.Length > 0)
        {
            _bomSeen = true;
            if (result[0] == '\uFEFF')
            {
                result = result[1..];
            }
        }

        if (!_doNotFlush)
        {
            _decoder = null;
            _bomSeen = false;
        }

        return result;
    }
}
