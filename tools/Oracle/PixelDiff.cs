using System;
using System.Text.Json.Nodes;

namespace RecursiveAI.OneWebRuntime.Oracle;

/// <summary>What differs between two captures.</summary>
public sealed class PixelDiffResult
{
    /// <summary>True when the two captures have different dimensions; the comparison then covers the larger of each, and every pixel outside the smaller counts as different.</summary>
    public bool SizeMismatch { get; init; }
    /// <summary>Compared width.</summary>
    public int Width { get; init; }
    /// <summary>Compared height.</summary>
    public int Height { get; init; }
    /// <summary>Pixels whose largest channel delta exceeds the threshold.</summary>
    public long DifferingPixels { get; init; }
    /// <summary>The largest per-channel absolute difference over all pixels (0..255), alpha included.</summary>
    public int MaxChannelDelta { get; init; }
    /// <summary>Pixels compared.</summary>
    public long TotalPixels => (long)Width * Height;
    /// <summary>Red marks differing pixels, brightness scaled by the delta; matching pixels are the expected capture faded.</summary>
    public PixelBuffer DiffImage { get; init; } = new(0, 0, []);

    /// <summary>The numbers as JSON (the image is written separately).</summary>
    public JsonObject ToJson() => new()
    {
        ["sizeMismatch"] = SizeMismatch, ["width"] = Width, ["height"] = Height, ["totalPixels"] = TotalPixels,
        ["differingPixels"] = DifferingPixels, ["maxChannelDelta"] = MaxChannelDelta,
    };
}

/// <summary>Compares two captures pixel by pixel.</summary>
public static class PixelDiff
{
    /// <summary>Compares <paramref name="expected"/> (the oracle) with <paramref name="actual"/>; a pixel differs when some channel differs by more than <paramref name="threshold"/>.</summary>
    public static PixelDiffResult Compare(PixelBuffer expected, PixelBuffer actual, int threshold = 0)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        int w = Math.Max(expected.Width, actual.Width), h = Math.Max(expected.Height, actual.Height);
        byte[] diff = new byte[checked(w * h * 4)];
        long count = 0;
        int max = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                bool inE = x < expected.Width && y < expected.Height, inA = x < actual.Width && y < actual.Height;
                int o = (y * w + x) * 4, delta = 0;
                if (inE && inA)
                {
                    int e = (y * expected.Width + x) * 4, a = (y * actual.Width + x) * 4;
                    for (int c = 0; c < 4; c++) { delta = Math.Max(delta, Math.Abs(expected.Rgba[e + c] - actual.Rgba[a + c])); }
                }
                else { delta = 255; }
                max = Math.Max(max, delta);
                if (delta > threshold)
                {
                    count++;
                    diff[o] = (byte)(128 + delta / 2); diff[o + 1] = 0; diff[o + 2] = 0; diff[o + 3] = 255;
                }
                else if (inE)
                {
                    int e = (y * expected.Width + x) * 4;
                    for (int c = 0; c < 3; c++) { diff[o + c] = (byte)(255 - (255 - expected.Rgba[e + c]) / 4); }
                    diff[o + 3] = 255;
                }
                else { diff[o] = diff[o + 1] = diff[o + 2] = 255; diff[o + 3] = 255; }
            }
        }
        return new PixelDiffResult
        {
            SizeMismatch = expected.Width != actual.Width || expected.Height != actual.Height,
            Width = w, Height = h, DifferingPixels = count, MaxChannelDelta = max, DiffImage = new PixelBuffer(w, h, diff),
        };
    }
}
