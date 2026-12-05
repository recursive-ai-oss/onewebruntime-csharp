using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Oracle.Tests;

public class PixelTests
{
    private static PixelBuffer Solid(int w, int h, byte r, byte g, byte b)
    {
        byte[] px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255; }
        return new PixelBuffer(w, h, px);
    }

    [Fact]
    public void Png_round_trips_and_is_deterministic()
    {
        PixelBuffer p = Solid(7, 5, 10, 200, 30);
        p.Rgba[3] = 17;
        byte[] a = Png.Encode(p), b = Png.Encode(p);
        Assert.Equal(a, b);
        PixelBuffer q = Png.Decode(a);
        Assert.Equal((7, 5), (q.Width, q.Height));
        Assert.Equal(p.Rgba, q.Rgba);
    }

    [Fact]
    public void Decoding_rejects_garbage_and_truncation()
    {
        Assert.Throws<System.IO.InvalidDataException>(() => Png.Decode(new byte[] { 1, 2, 3 }));
        byte[] good = Png.Encode(Solid(3, 3, 0, 0, 0));
        Assert.ThrowsAny<Exception>(() => Png.Decode(good.AsSpan(0, good.Length / 2)));
    }

    [Fact]
    public void Diff_counts_pixels_and_max_delta()
    {
        PixelBuffer a = Solid(4, 4, 100, 100, 100), b = Solid(4, 4, 100, 100, 100);
        b.Rgba[(1 * 4 + 2) * 4 + 1] = 130;   // one pixel, green +30
        b.Rgba[(3 * 4 + 3) * 4] = 99;        // one pixel, red -1
        PixelDiffResult r = PixelDiff.Compare(a, b);
        Assert.Equal(2, r.DifferingPixels);
        Assert.Equal(30, r.MaxChannelDelta);
        Assert.False(r.SizeMismatch);
        Assert.Equal(1, PixelDiff.Compare(a, b, threshold: 1).DifferingPixels);
        // The diff image marks the differing pixel red and keeps its size.
        Assert.Equal((4, 4), (r.DiffImage.Width, r.DiffImage.Height));
        int o = (1 * 4 + 2) * 4;
        Assert.True(r.DiffImage.Rgba[o] >= 128 && r.DiffImage.Rgba[o + 1] == 0);
    }

    [Fact]
    public void Different_sizes_count_the_uncovered_area_as_different()
    {
        PixelDiffResult r = PixelDiff.Compare(Solid(2, 2, 0, 0, 0), Solid(3, 2, 0, 0, 0));
        Assert.True(r.SizeMismatch);
        Assert.Equal(2, r.DifferingPixels);
        Assert.Equal(255, r.MaxChannelDelta);
    }

    [Fact]
    public void Identical_captures_have_no_difference()
    {
        PixelDiffResult r = PixelDiff.Compare(Solid(5, 5, 9, 9, 9), Solid(5, 5, 9, 9, 9));
        Assert.Equal(0, r.DifferingPixels);
        Assert.Equal(0, r.MaxChannelDelta);
    }
}
