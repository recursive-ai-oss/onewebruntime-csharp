using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

/// <summary>The PNG reader handles every colour type, bit depth and interlace method PNG allows (PNG §11.2.2), not only what Chrome writes.</summary>
public class PngDepthTests
{
    private static uint Crc(byte[] t, byte[] d)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in t) { c = Step(c, b); }
        foreach (byte b in d) { c = Step(c, b); }
        return ~c;
    }

    private static uint Step(uint c, byte b)
    {
        c ^= b;
        for (int k = 0; k < 8; k++) { c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
        return c;
    }

    private static void Chunk(MemoryStream o, string type, byte[] data)
    {
        byte[] len = new byte[4], t = System.Text.Encoding.ASCII.GetBytes(type);
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        o.Write(len); o.Write(t); o.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(len, Crc(t, data));
        o.Write(len);
    }

    /// <summary>A PNG with the given header fields; <paramref name="scanlines"/> is the filtered data (filter byte first on each line).</summary>
    private static byte[] Make(int w, int h, int depth, int colorType, int interlace, byte[] scanlines, byte[]? plte = null, byte[]? trns = null)
    {
        using MemoryStream o = new();
        o.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)h);
        ihdr[8] = (byte)depth; ihdr[9] = (byte)colorType; ihdr[12] = (byte)interlace;
        Chunk(o, "IHDR", ihdr);
        if (plte is not null) { Chunk(o, "PLTE", plte); }
        if (trns is not null) { Chunk(o, "tRNS", trns); }
        using MemoryStream z = new();
        using (ZLibStream zs = new(z, CompressionLevel.Fastest, leaveOpen: true)) { zs.Write(scanlines); }
        Chunk(o, "IDAT", z.ToArray());
        Chunk(o, "IEND", []);
        return o.ToArray();
    }

    [Fact]
    public void A_4_bit_palette_image_with_a_transparent_entry_decodes()
    {
        // 3x2, indexes 0 1 2 / 2 1 0 packed two to a byte; colour 2 is transparent.
        byte[] lines = [0, 0x01, 0x20, 0, 0x21, 0x00];
        byte[] plte = [255, 0, 0, 0, 255, 0, 0, 0, 255];
        PixelBuffer p = Png.Decode(Make(3, 2, 4, 3, 0, lines, plte, [255, 255, 0]));
        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 0 }, p.Rgba[..12]);
        Assert.Equal(new byte[] { 0, 0, 255, 0, 0, 255, 0, 255, 255, 0, 0, 255 }, p.Rgba[12..]);
    }

    [Fact]
    public void A_1_bit_grey_image_scales_to_black_and_white()
    {
        PixelBuffer p = Png.Decode(Make(3, 1, 1, 0, 0, [0, 0b1010_0000]));
        Assert.Equal(new byte[] { 255, 255, 255, 255, 0, 0, 0, 255, 255, 255, 255, 255 }, p.Rgba);
    }

    [Fact]
    public void A_16_bit_rgb_image_keeps_the_high_bytes()
    {
        PixelBuffer p = Png.Decode(Make(1, 1, 16, 2, 0, [0, 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC]));
        Assert.Equal(new byte[] { 0x12, 0x56, 0x9A, 255 }, p.Rgba);
    }

    [Fact]
    public void An_Adam7_interlaced_image_puts_every_pixel_where_it_belongs()
    {
        // 3x3 grey, value 10*(y*3+x). Pass 1: (0,0). Pass 4: (2,0). Pass 5: (0,2) (2,2). Pass 6: (1,0) then (1,2). Pass 7: row 1.
        byte[] real =
        [
            0, 0,
            0, 20,
            0, 60, 80,
            0, 10,
            0, 70,
            0, 30, 40, 50,
        ];
        PixelBuffer p = Png.Decode(Make(3, 3, 8, 0, 1, real));
        for (int y = 0; y < 3; y++)
        {
            for (int x = 0; x < 3; x++)
            {
                Assert.Equal((byte)(10 * (y * 3 + x)), p.Rgba[(y * 3 + x) * 4]);
            }
        }
    }

    [Fact]
    public void A_bit_depth_the_colour_type_does_not_allow_is_rejected()
    {
        Assert.Throws<InvalidDataException>(() => Png.Decode(Make(1, 1, 4, 2, 0, [0, 0, 0, 0])));
    }
}
