using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>
/// Reads and writes the PNG subset the oracle needs: every colour type at every bit depth PNG allows, with or without Adam7
/// interlacing, and 8-bit RGBA output. Input is untrusted-ish (a capture file), so sizes are bounded.
/// </summary>
public static class Png
{
    private const long MaxPixels = 64L * 1024 * 1024;
    private static readonly byte[] Signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly (int X0, int Y0, int Dx, int Dy)[] Adam7 = [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    /// <summary>Decodes a PNG to RGBA: every colour type at bit depths 1, 2, 4, 8 and 16 (PNG §11.2.2), with or without Adam7 interlacing; 16-bit samples keep their high byte.</summary>
    public static PixelBuffer Decode(ReadOnlySpan<byte> png)
    {
        if (png.Length < 8 || !png[..8].SequenceEqual(Signature)) { throw new InvalidDataException("not a PNG"); }
        int pos = 8, width = 0, height = 0, colorType = -1, depth = 0, interlace = 0;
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
                    depth = data[8];
                    colorType = data[9];
                    interlace = data[12];
                    if (interlace > 1) { throw new NotSupportedException("PNG interlace method " + interlace); }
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
        bool allowed = colorType switch { 0 => depth is 1 or 2 or 4 or 8 or 16, 3 => depth is 1 or 2 or 4 or 8, _ => depth is 8 or 16 };
        if (!allowed) { throw new InvalidDataException("PNG bit depth " + depth + " is not allowed for colour type " + colorType); }
        int bitsPerPixel = channels * depth, bpp = Math.Max(1, bitsPerPixel / 8);
        byte[] rgba = new byte[checked(width * height * 4)];
        idat.Position = 0;
        using ZLibStream z = new(idat, CompressionMode.Decompress);
        int passes = interlace == 1 ? 7 : 1;
        for (int pass = 0; pass < passes; pass++)
        {
            (int x0, int y0, int dx, int dy) = interlace == 1 ? Adam7[pass] : (0, 0, 1, 1);
            int pw = (width - x0 + dx - 1) / dx, ph = (height - y0 + dy - 1) / dy;
            if (pw <= 0 || ph <= 0) { continue; }
            int stride = checked((int)(((long)pw * bitsPerPixel + 7) / 8));
            byte[] cur = new byte[stride], prev = new byte[stride];
            byte[] line = new byte[stride];
            for (int py = 0; py < ph; py++)
            {
                int filter = z.ReadByte();
                if (filter < 0) { throw new InvalidDataException("PNG image data ends early"); }
                z.ReadExactly(line);
                for (int i = 0; i < stride; i++)
                {
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    cur[i] = (byte)(line[i] + filter switch
                    {
                        0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => Paeth(a, b, c),
                        _ => throw new InvalidDataException("bad PNG filter " + filter),
                    });
                }
                int y = y0 + py * dy;
                for (int px = 0; px < pw; px++)
                {
                    int o = (y * width + x0 + px * dx) * 4;
                    Pixel(cur, px, colorType, depth, channels, palette, trns, rgba.AsSpan(o, 4));
                }
                (cur, prev) = (prev, cur);
            }
        }
        return new PixelBuffer(width, height, rgba);
    }

    // One pixel of an unfiltered row. Samples of depth below 8 are packed high bit first and scaled to 0-255; a tRNS key colour makes a pixel transparent.
    private static void Pixel(byte[] row, int x, int colorType, int depth, int channels, byte[]? palette, byte[]? trns, Span<byte> o)
    {
        int Sample(int channel)
        {
            if (depth == 8) { return row[x * channels + channel]; }
            if (depth == 16) { return row[(x * channels + channel) * 2] << 8 | row[(x * channels + channel) * 2 + 1]; }
            int bit = x * depth;
            return (row[bit >> 3] >> (8 - depth - (bit & 7))) & ((1 << depth) - 1);
        }
        int max = (1 << depth) - 1;
        int To8(int v) => depth == 8 ? v : depth == 16 ? v >> 8 : v * 255 / max;
        switch (colorType)
        {
            case 0:
            {
                int g = Sample(0);
                o[0] = o[1] = o[2] = (byte)To8(g);
                o[3] = trns is { Length: >= 2 } && (trns[0] << 8 | trns[1]) == g ? (byte)0 : (byte)255;
                break;
            }
            case 2:
            {
                int r = Sample(0), g = Sample(1), b = Sample(2);
                o[0] = (byte)To8(r); o[1] = (byte)To8(g); o[2] = (byte)To8(b);
                o[3] = trns is { Length: >= 6 } && (trns[0] << 8 | trns[1]) == r && (trns[2] << 8 | trns[3]) == g && (trns[4] << 8 | trns[5]) == b ? (byte)0 : (byte)255;
                break;
            }
            case 3:
            {
                int index = Sample(0);
                if (palette is null || index * 3 + 2 >= palette.Length) { throw new InvalidDataException("bad palette index"); }
                o[0] = palette[index * 3]; o[1] = palette[index * 3 + 1]; o[2] = palette[index * 3 + 2];
                o[3] = trns is not null && index < trns.Length ? trns[index] : (byte)255;
                break;
            }
            case 4:
                o[0] = o[1] = o[2] = (byte)To8(Sample(0));
                o[3] = (byte)To8(Sample(1));
                break;
            default:
                o[0] = (byte)To8(Sample(0)); o[1] = (byte)To8(Sample(1)); o[2] = (byte)To8(Sample(2)); o[3] = (byte)To8(Sample(3));
                break;
        }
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
