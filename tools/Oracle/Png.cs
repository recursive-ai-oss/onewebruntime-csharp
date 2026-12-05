using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// Reads and writes the PNG subset the oracle needs: 8-bit grey, grey+alpha, RGB, RGBA and palette images without
/// interlacing (what Chrome's screenshots are), and RGBA output. Input is untrusted-ish (a capture file), so sizes are bounded.
/// </summary>
public static class Png
{
    private const long MaxPixels = 64L * 1024 * 1024;
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Decodes a PNG to RGBA.</summary>
    public static PixelBuffer Decode(ReadOnlySpan<byte> png)
    {
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature)) { throw new InvalidDataException("not a PNG"); }
        int pos = 8, width = 0, height = 0, colorType = -1;
        byte[]? palette = null, trns = null;
        using MemoryStream idat = new();
        while (pos + 12 <= png.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(png[pos..]);
            string type = System.Text.Encoding.ASCII.GetString(png.Slice(pos + 4, 4));
            if (len > png.Length - pos - 12) { throw new InvalidDataException("PNG chunk runs past the end"); }
            ReadOnlySpan<byte> data = png.Slice(pos + 8, (int)len);
            switch (type)
            {
                case "IHDR":
                    if (data.Length < 13) { throw new InvalidDataException("short IHDR"); }
                    width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data));
                    height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]));
                    colorType = data[9];
                    if (data[8] != 8 || data[12] != 0) { throw new NotSupportedException("only 8-bit non-interlaced PNG is supported"); }
                    break;
                case "PLTE": palette = data.ToArray(); break;
                case "tRNS": trns = data.ToArray(); break;
                case "IDAT": idat.Write(data); break;
            }
            pos += 12 + (int)len;
            if (type == "IEND") { break; }
        }
        if (width <= 0 || height <= 0 || (long)width * height > MaxPixels) { throw new InvalidDataException("PNG dimensions out of range"); }
        int channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException("PNG colour type " + colorType) };
        int stride = checked(width * channels);
        byte[] raw = new byte[checked((stride + 1) * height)];
        idat.Position = 0;
        using (ZLibStream z = new(idat, CompressionMode.Decompress)) { z.ReadExactly(raw); }
        byte[] cur = new byte[stride], prev = new byte[stride], rgba = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            int filter = raw[y * (stride + 1)];
            ReadOnlySpan<byte> line = raw.AsSpan(y * (stride + 1) + 1, stride);
            for (int i = 0; i < stride; i++)
            {
                int a = i >= channels ? cur[i - channels] : 0, b = prev[i], c = i >= channels ? prev[i - channels] : 0;
                cur[i] = (byte)(line[i] + filter switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c),
                    _ => throw new InvalidDataException("bad PNG filter " + filter),
                });
            }
            for (int x = 0; x < width; x++)
            {
                int o = (y * width + x) * 4, s = x * channels;
                switch (colorType)
                {
                    case 0: rgba[o] = rgba[o + 1] = rgba[o + 2] = cur[s]; rgba[o + 3] = 255; break;
                    case 2: rgba[o] = cur[s]; rgba[o + 1] = cur[s + 1]; rgba[o + 2] = cur[s + 2]; rgba[o + 3] = 255; break;
                    case 3:
                        if (palette is null || cur[s] * 3 + 2 >= palette.Length) { throw new InvalidDataException("bad palette index"); }
                        rgba[o] = palette[cur[s] * 3]; rgba[o + 1] = palette[cur[s] * 3 + 1]; rgba[o + 2] = palette[cur[s] * 3 + 2];
                        rgba[o + 3] = trns is not null && cur[s] < trns.Length ? trns[cur[s]] : (byte)255;
                        break;
                    case 4: rgba[o] = rgba[o + 1] = rgba[o + 2] = cur[s]; rgba[o + 3] = cur[s + 1]; break;
                    default: rgba[o] = cur[s]; rgba[o + 1] = cur[s + 1]; rgba[o + 2] = cur[s + 2]; rgba[o + 3] = cur[s + 3]; break;
                }
            }
            (cur, prev) = (prev, cur);
        }
        return new PixelBuffer(width, height, rgba);
    }

    /// <summary>Encodes RGBA pixels as a PNG with no filtering; the same pixels always give the same bytes.</summary>
    public static byte[] Encode(PixelBuffer image)
    {
        ArgumentNullException.ThrowIfNull(image);
        int stride = image.Width * 4;
        byte[] raw = new byte[(stride + 1) * image.Height];
        for (int y = 0; y < image.Height; y++) { Buffer.BlockCopy(image.Rgba, y * stride, raw, y * (stride + 1) + 1, stride); }
        using MemoryStream compressed = new();
        using (ZLibStream z = new(compressed, CompressionLevel.Optimal, leaveOpen: true)) { z.Write(raw); }
        using MemoryStream o = new();
        o.Write(Signature);
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)image.Width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)image.Height);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(o, "IHDR", ihdr);
        Chunk(o, "IDAT", compressed.ToArray());
        Chunk(o, "IEND", []);
        return o.ToArray();
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static void Chunk(Stream o, string type, byte[] data)
    {
        byte[] len = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        o.Write(len);
        byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
        o.Write(t);
        o.Write(data);
        uint crc = 0xFFFFFFFF;
        foreach (byte b in t) { crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8); }
        foreach (byte b in data) { crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8); }
        BinaryPrimitives.WriteUInt32BigEndian(len, ~crc);
        o.Write(len);
    }

    private static readonly uint[] Table = MakeTable();

    private static uint[] MakeTable()
    {
        uint[] t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) { c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
            t[n] = c;
        }
        return t;
    }
}
