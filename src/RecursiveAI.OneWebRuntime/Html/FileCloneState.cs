using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Files;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// The bytes a Blob, File or FileList becomes when a script engine's structured clone asks the host to serialize it (HTML §2.7.3 steps
/// for [Serializable] platform objects: Blob "snapshot state" and "underlying byte sequence"; File adds "name" and "lastModified").
/// A tag names the kind and the payload is a length-prefixed layout, so the same bytes can be stored (IndexedDB) or sent (postMessage).
/// </summary>
/// <remarks>
/// Payload layout, all integers little endian: <c>u8 version (1)</c>, then for each item <c>u32 typeLength, type (UTF-8), u32 nameLength,
/// name (UTF-8), i64 lastModified, u32 byteLength, bytes</c>; a Blob has no name or date (both zero length, 0), a FileList starts with
/// <c>u32 count</c>. Reading is bounded by the payload length and by <see cref="MaxItems"/>; damaged data is a <c>DataCloneError</c>.
/// </remarks>
internal static class FileCloneState
{
    /// <summary>The tag of a serialized <see cref="Blob"/>.</summary>
    internal const string BlobTag = "Blob";

    /// <summary>The tag of a serialized <see cref="File"/>.</summary>
    internal const string FileTag = "File";

    /// <summary>The tag of a serialized <see cref="FileList"/>.</summary>
    internal const string FileListTag = "FileList";

    /// <summary>The most files a FileList payload may declare (a bound on allocation from untrusted counts).</summary>
    internal const int MaxItems = 1 << 20;

    /// <summary>Serializes a Blob, File or FileList; null for any other object.</summary>
    internal static (string Tag, byte[] Payload)? Serialize(object value)
    {
        using System.IO.MemoryStream ms = new();
        ms.WriteByte(1);
        switch (value)
        {
            case File file:
                WriteItem(ms, file.Type, file.Name, file.LastModified, file.Bytes_);
                return (FileTag, ms.ToArray());
            case Blob blob:
                WriteItem(ms, blob.Type, "", 0, blob.Bytes_);
                return (BlobTag, ms.ToArray());
            case FileList list:
                WriteU32(ms, (uint)list.Length);
                for (int i = 0; i < (int)list.Length; i++)
                {
                    File f = list.Item((uint)i)!;
                    WriteItem(ms, f.Type, f.Name, f.LastModified, f.Bytes_);
                }

                return (FileListTag, ms.ToArray());
            default:
                return null;
        }
    }

    /// <summary>Rebuilds the object a tag and payload describe; null when the tag is not one of ours.</summary>
    /// <exception cref="Exception">The payload is damaged (a <c>DataCloneError</c> DOM exception).</exception>
    internal static object? Deserialize(string tag, ReadOnlySpan<byte> payload)
    {
        if (tag is not (BlobTag or FileTag or FileListTag))
        {
            return null;
        }

        if (payload.Length < 1 || payload[0] != 1)
        {
            throw StructuredSerializer.Error("The serialized " + tag + " has an unknown version");
        }

        int pos = 1;
        switch (tag)
        {
            case FileListTag:
                {
                    uint count = ReadU32(payload, ref pos);
                    if (count > MaxItems)
                    {
                        throw StructuredSerializer.Error("The serialized FileList declares too many files");
                    }

                    List<File> files = [];
                    for (uint i = 0; i < count; i++)
                    {
                        (string type, string name, long modified, byte[] data) = ReadItem(payload, ref pos);
                        files.Add(new File(new BlobBytes(data, 0, data.Length), name, type, modified));
                    }

                    Finish(payload, pos);
                    return new FileList(files);
                }

            default:
                {
                    (string type, string name, long modified, byte[] data) = ReadItem(payload, ref pos);
                    Finish(payload, pos);
                    BlobBytes bytes = new(data, 0, data.Length);
                    return tag == FileTag ? new File(bytes, name, type, modified) : new Blob(bytes, type);
                }
        }
    }

    private static void Finish(ReadOnlySpan<byte> payload, int pos)
    {
        if (pos != payload.Length)
        {
            throw StructuredSerializer.Error("The serialized data has trailing bytes");
        }
    }

    private static void WriteItem(System.IO.MemoryStream ms, string type, string name, long lastModified, BlobBytes bytes)
    {
        WriteString(ms, type);
        WriteString(ms, name);
        Span<byte> date = stackalloc byte[8]; // fixed 8-byte scratch
        BinaryPrimitives.WriteInt64LittleEndian(date, lastModified);
        ms.Write(date);
        WriteU32(ms, checked((uint)bytes.Length));
        ms.Write(bytes.Span);
    }

    private static void WriteString(System.IO.MemoryStream ms, string s)
    {
        byte[] utf8 = System.Text.Encoding.UTF8.GetBytes(s);
        WriteU32(ms, (uint)utf8.Length);
        ms.Write(utf8);
    }

    private static void WriteU32(System.IO.MemoryStream ms, uint v)
    {
        Span<byte> b = stackalloc byte[4]; // fixed 4-byte scratch
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        ms.Write(b);
    }

    private static (string Type, string Name, long LastModified, byte[] Data) ReadItem(ReadOnlySpan<byte> p, ref int pos)
    {
        string type = ReadString(p, ref pos);
        string name = ReadString(p, ref pos);
        long modified = BinaryPrimitives.ReadInt64LittleEndian(Take(p, ref pos, 8));
        uint length = ReadU32(p, ref pos);
        return (type, name, modified, Take(p, ref pos, length).ToArray());
    }

    private static string ReadString(ReadOnlySpan<byte> p, ref int pos)
    {
        uint length = ReadU32(p, ref pos);
        return System.Text.Encoding.UTF8.GetString(Take(p, ref pos, length));
    }

    private static uint ReadU32(ReadOnlySpan<byte> p, ref int pos) => BinaryPrimitives.ReadUInt32LittleEndian(Take(p, ref pos, 4));

    // Every read goes through here: the length is checked against what is left, so a declared length can never run past the payload.
    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> p, ref int pos, uint length)
    {
        if (length > (uint)(p.Length - pos))
        {
            throw StructuredSerializer.Error("The serialized data is truncated");
        }

        ReadOnlySpan<byte> slice = p.Slice(pos, (int)length);
        pos += (int)length;
        return slice;
    }
}
