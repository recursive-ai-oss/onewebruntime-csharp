using System;
using System.Buffers.Binary;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Geometry;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The serialization steps of every [Serializable] platform object the library implements (HTML §2.7.3, the "serialization steps" each
/// specification gives its interface), as a tag and a payload of plain bytes the script engine's structured clone stores or sends and
/// the receiving side turns back into an object. Blob, File and FileList live in <see cref="FileCloneState"/>.
/// </summary>
/// <remarks>
/// Payload layout, little endian: <c>u8 version (1)</c>, then for <c>DOMRect</c>, <c>DOMRectReadOnly</c>, <c>DOMPoint</c> and
/// <c>DOMPointReadOnly</c> four IEEE doubles (x, y, width, height / x, y, z, w) and for <c>DOMException</c> two length-prefixed UTF-8 strings (name,
/// message). Reading is bounded by the payload length; damaged data is a <c>DataCloneError</c>.
/// </remarks>
internal static class PlatformCloneState
{
    private const string RectTag = "DOMRect";
    private const string RectReadOnlyTag = "DOMRectReadOnly";
    private const string PointTag = "DOMPoint";
    private const string PointReadOnlyTag = "DOMPointReadOnly";
    private const string ExceptionTag = "DOMException";

    /// <summary>The longest name or message a DOMException payload may declare (a bound on allocation from untrusted lengths).</summary>
    private const int MaxText = 1 << 20;

    /// <summary>Serializes a serializable platform object; null for an object that is not serializable.</summary>
    internal static (string Tag, byte[] Payload)? Serialize(object value)
    {
        if (FileCloneState.Serialize(value) is { } file)
        {
            return file;
        }

        using System.IO.MemoryStream ms = new();
        ms.WriteByte(1);
        switch (value)
        {
            case DOMRect r:
                WriteDoubles(ms, r.X, r.Y, r.Width, r.Height);
                return (RectTag, ms.ToArray());
            case DOMRectReadOnly r:
                WriteDoubles(ms, r.X, r.Y, r.Width, r.Height);
                return (RectReadOnlyTag, ms.ToArray());
            case DOMPoint p:
                WriteDoubles(ms, p.X, p.Y, p.Z, p.W);
                return (PointTag, ms.ToArray());
            case DOMPointReadOnly p:
                WriteDoubles(ms, p.X, p.Y, p.Z, p.W);
                return (PointReadOnlyTag, ms.ToArray());
            case DOMException e:
                WriteText(ms, e.Name);
                WriteText(ms, e.Message);
                return (ExceptionTag, ms.ToArray());
            default:
                return null;
        }
    }

    /// <summary>Rebuilds an object from its tag and payload; null when the tag is not one of ours.</summary>
    /// <exception cref="Exception">The payload is damaged (a <c>DataCloneError</c> DOM exception).</exception>
    internal static object? Deserialize(string tag, ReadOnlySpan<byte> payload)
    {
        if (FileCloneState.Deserialize(tag, payload) is { } file)
        {
            return file;
        }

        if (tag is not (RectTag or RectReadOnlyTag or PointTag or PointReadOnlyTag or ExceptionTag))
        {
            return null;
        }

        if (payload.Length < 1 || payload[0] != 1)
        {
            throw StructuredSerializer.Error("The serialized " + tag + " has an unknown version");
        }

        ReadOnlySpan<byte> body = payload[1..];
        if (tag == ExceptionTag)
        {
            int pos = 0;
            string name = ReadText(body, ref pos);
            string message = ReadText(body, ref pos);
            if (pos != body.Length)
            {
                throw StructuredSerializer.Error("The serialized data has trailing bytes");
            }

            return new DOMException(message, name);
        }

        if (body.Length != 32)
        {
            throw StructuredSerializer.Error("The serialized " + tag + " has the wrong size");
        }

        double a = BinaryPrimitives.ReadDoubleLittleEndian(body);
        double b = BinaryPrimitives.ReadDoubleLittleEndian(body[8..]);
        double c = BinaryPrimitives.ReadDoubleLittleEndian(body[16..]);
        double d = BinaryPrimitives.ReadDoubleLittleEndian(body[24..]);
        return tag switch
        {
            RectTag => new DOMRect(a, b, c, d),
            RectReadOnlyTag => new DOMRectReadOnly(a, b, c, d),
            PointTag => new DOMPoint(a, b, c, d),
            _ => new DOMPointReadOnly(a, b, c, d),
        };
    }

    private static void WriteDoubles(System.IO.MemoryStream ms, double a, double b, double c, double d)
    {
        Span<byte> buffer = stackalloc byte[32]; // fixed 32-byte scratch: four doubles
        BinaryPrimitives.WriteDoubleLittleEndian(buffer, a);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer[8..], b);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer[16..], c);
        BinaryPrimitives.WriteDoubleLittleEndian(buffer[24..], d);
        ms.Write(buffer);
    }

    private static void WriteText(System.IO.MemoryStream ms, string text)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(text);
        Span<byte> length = stackalloc byte[4]; // fixed 4-byte scratch: the length prefix
        BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)utf8.Length);
        ms.Write(length);
        ms.Write(utf8);
    }

    private static string ReadText(ReadOnlySpan<byte> p, ref int pos)
    {
        if (p.Length - pos < 4)
        {
            throw StructuredSerializer.Error("The serialized data is truncated");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(p[pos..]);
        pos += 4;
        if (length > MaxText || length > (uint)(p.Length - pos))
        {
            throw StructuredSerializer.Error("The serialized data is truncated");
        }

        string text = System.Text.Encoding.UTF8.GetString(p.Slice(pos, (int)length));
        pos += (int)length;
        return text;
    }
}
