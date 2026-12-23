using System;
using System.Linq;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace OneWebRuntime.Tests.Html;

// HTML §4.8.4.3: parse a srcset attribute, parse a sizes attribute, select an image source from a source set.
public sealed class ImageSourceSelectionTests
{
    private static string[] Urls(string srcset) => ImageSourceSelection.ParseSrcset(srcset).Select(c => c.Url).ToArray();

    [Fact]
    public void Candidates_are_split_on_commas_and_whitespace_and_trailing_commas_are_dropped_from_urls()
    {
        Assert.Equal(["a.png", "b.png", "c,d.png"], Urls("a.png, b.png 2x ,,c,d.png 3x"));
        Assert.Equal(["a.png,b.png"], Urls("a.png,b.png,")); // no whitespace: one URL, trailing commas stripped
        Assert.Empty(Urls(" , ,"));
    }

    [Fact]
    public void Descriptors_are_validated()
    {
        var c = ImageSourceSelection.ParseSrcset("a.png 100w, b.png 1.5x, c.png, d.png 2x 3x, e.png 0w, f.png 10w 2x, g.png -1x, h.png 5h, i.png 100w 50h");
        Assert.Equal(["a.png", "b.png", "c.png", "i.png"], c.Select(x => x.Url));
        Assert.Equal(100, c[0].Width);
        Assert.Equal(1.5, c[1].Density);
        Assert.Equal(1, c[2].Density);
    }

    [Theory]
    [InlineData("(min-width: 600px) 400px, 100vw", 800, 400)]
    [InlineData("(min-width: 600px) 400px, 100vw", 500, 500)]
    [InlineData("50vw", 800, 400)]
    [InlineData("calc(100vw - 20px)", 800, 780)]
    [InlineData("calc(50vw + 2em)", 800, 432)]
    [InlineData("bogus, 300px", 800, 300)]
    [InlineData("", 800, 800)]
    [InlineData("(min-width: 100px) auto", 800, 800)]
    [InlineData("max(100vw, 14rem)", 800, 800)]
    [InlineData("min(50vw, 300px)", 800, 300)]
    [InlineData("clamp(100px, 50vw, 300px)", 800, 300)]
    [InlineData("calc(max(10vw, 2em) + 1px)", 800, 81)]
    [InlineData("max(1px,), 300px", 800, 300)]
    public void The_source_size_is_the_first_matching_entry(string sizes, double viewport, double expected)
    {
        double size = ImageSourceSelection.SourceSize(sizes, cond => cond.Contains("min-width: 600px", StringComparison.Ordinal) ? viewport >= 600 : cond.Contains("min-width: 100px", StringComparison.Ordinal), viewport);
        Assert.Equal(expected, size, 3);
    }

    [Fact]
    public void Deeply_nested_parentheses_are_refused_without_overflowing_the_stack()
    {
        string sizes = "calc(" + new string('(', 100_000) + "1px";
        Assert.Equal(800, ImageSourceSelection.SourceSize(sizes, _ => true, 800));
    }

    [Theory]
    [InlineData(1, "a.png")]
    [InlineData(1.5, "b.png")]
    [InlineData(2, "b.png")]
    [InlineData(3, "c.png")]
    [InlineData(9, "c.png")]
    public void The_smallest_density_at_or_above_the_device_wins_else_the_largest(double dpr, string expected)
    {
        var list = ImageSourceSelection.ParseSrcset("c.png 4x, a.png 1x, b.png 2x");
        Assert.True(ImageSourceSelection.Select(list, 800, dpr, out ImageCandidate chosen, out _));
        Assert.Equal(expected, chosen.Url);
    }

    [Fact]
    public void Width_candidates_use_the_source_size_for_their_density()
    {
        var list = ImageSourceSelection.ParseSrcset("s.png 400w, m.png 800w, l.png 1600w");
        Assert.True(ImageSourceSelection.Select(list, 400, 2, out ImageCandidate chosen, out double density));
        Assert.Equal("m.png", chosen.Url);
        Assert.Equal(2, density);
    }
}
