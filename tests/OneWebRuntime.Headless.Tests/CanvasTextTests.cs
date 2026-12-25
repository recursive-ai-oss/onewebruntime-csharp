using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using OneFont;
using OneRender.Image;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Text of the 2D context: bidi order, colour glyphs, spacing and the fallback font.</summary>
public sealed class CanvasTextTests
{
    // c is 200 by 80; ink() gives the pixels after drawing, differing() counts the channels two drawings disagree in.
    private const string Prelude = """
        const c = document.getElementById('c'), x = c.getContext('2d');
        const reset = () => { x.reset(); x.font = '30px sans-serif'; };
        const ink = draw => { reset(); draw(); return x.getImageData(0, 0, 200, 80).data; };
        const differing = (a, b) => { const p = ink(a), q = ink(b); let n = 0; for (let i = 0; i < p.length; i++) if (Math.abs(p[i] - q[i]) > 8) n++; return n; };
        const inked = draw => ink(draw).some(v => v !== 0);
        const at = (i, j) => x.getImageData(i, j, 1, 1).data.join(',');
        reset();
        """;

    private static string Run(string script, string style = "", MapResolver? files = null)
    {
        MapResolver resolver = files ?? new MapResolver();
        resolver.Add("/", "<!doctype html><meta charset=utf-8><style>" + style + "</style><body><canvas id=c width=200 height=80></canvas>");
        using HeadlessPage page = HeadlessPage.Load(new Uri("https://app.test/"), new HeadlessOptions { Resolver = resolver });
        page.RunUntilIdle();
        page.Script.RunClassicScript("(async () => { " + Prelude + script + " })().catch(e => console.log('ERR ' + e.name + ': ' + e.message));", "test.js");
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Right_to_left_letters_are_placed_from_the_right()
    {
        Assert.Equal("true,true", Run("""
            const drawn = inked(() => x.fillText('\u05d0\u05d1', 5, 50));
            console.log([drawn, differing(() => x.fillText('\u05d0\u05d1', 5, 50),
              () => { x.fillText('\u05d1', 5, 50); x.fillText('\u05d0', 5 + x.measureText('\u05d1').width, 50); }) === 0].join());
            """));
    }

    [Fact]
    public void Right_to_left_direction_keeps_latin_and_digits_in_order_and_moves_neutrals()
    {
        Assert.Equal("0,0,0", Run("""
            const rtl = t => () => { x.direction = 'rtl'; x.textAlign = 'left'; x.fillText(t, 5, 50); };
            const ltr = t => () => x.fillText(t, 5, 50);
            console.log([differing(rtl('abc 12'), ltr('abc 12')), differing(rtl('abc!'), ltr('!abc')), differing(rtl('ab \u05d0\u05d1'), ltr('\u05d0\u05d1 ab'))].join());
            """));
    }

    [Fact]
    public void Spacing_moves_the_glyphs_and_font_kerning_none_turns_kerning_off()
    {
        Assert.Equal("10,10,20,20,true", Run("""
            const m = t => x.measureText(t);
            const plain = m('ab'), space = m('a b');
            x.letterSpacing = '10px'; const spaced = m('ab');
            x.letterSpacing = '0px'; x.wordSpacing = '20px'; const words = m('a b');
            x.wordSpacing = '0px'; const kerned = m('AVAVAV').width; x.fontKerning = 'none';
            console.log([Math.round(spaced.actualBoundingBoxRight - plain.actualBoundingBoxRight), Math.round((spaced.width - plain.width) / 2),
              Math.round(words.width - space.width), Math.round(words.actualBoundingBoxRight - space.actualBoundingBoxRight), m('AVAVAV').width > kerned].join());
            """));
    }

    [Fact]
    public void Letter_spacing_does_not_pull_cursive_letters_apart()
    {
        Assert.Equal("10", Run("""
            const w = () => x.measureText('\u0645\u0631\u062d\u0628\u0627 \u0628\u0627').width;
            const plain = w(); x.letterSpacing = '10px';
            console.log(Math.round(w() - plain));
            """));
    }

    [Fact]
    public void A_family_list_without_a_generic_falls_back_as_the_page_does()
    {
        Assert.Equal("true,true,true", Run("""
            const w = font => { x.font = font; return x.measureText('Hello, world').width; };
            const span = document.createElement('span');
            span.textContent = 'Hello, world'; span.style.font = '28px nosuchfamily'; document.body.append(span);
            console.log([w('28px nosuchfamily') === w('28px serif'), w('28px nosuchfamily') !== w('28px sans-serif'),
              Math.abs(w('28px nosuchfamily') - span.getBoundingClientRect().width) < 0.1].join());
            """));
    }

    // The letter A of this font is a 20 by 20 red bitmap at 20 pixels per em, standing 16 above the baseline, as colour emoji are stored.
    private static MapResolver Pictures()
    {
        byte[] pixels = new byte[20 * 20 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 3]) = (255, 255);
        }

        byte[] png = new RgbaImage(20, 20, pixels).ToPng();
        return new MapResolver().AddBytes("/c.ttf", WithTables((face, a) =>
        [
            ("CBDT", Bytes(U16(3), U16(0), [20, 20, 0, 16, 20], U32(png.Length), png)),
            ("CBLC", Bytes(U16(3), U16(0), U32(1),
                U32(56), U32(24), U32(1), U32(0), new byte[24], U16(a), U16(a), [20, 20, 32, 1],
                U16(a), U16(a), U32(8),
                U16(1), U16(17), U32(4), U32(0), U32(9 + png.Length))),
        ]), "font/ttf");
    }

    // The letter A of this font is its own I in red under its hyphen in blue (COLR version 0).
    private static MapResolver Layers() => new MapResolver().AddBytes("/c.ttf", WithTables((face, a) =>
    [
        ("COLR", Bytes(U16(0), U16(1), U32(14), U32(20), U16(2), U16(a), U16(0), U16(2), U16(face.GetGlyphIndex('I')), U16(0), U16(face.GetGlyphIndex('-')), U16(1))),
        ("CPAL", Bytes(U16(0), U16(2), U16(1), U16(2), U32(14), U16(0), [0, 0, 255, 255], [255, 0, 0, 255])),
    ]), "font/ttf");

    private const string ColourFont = "@font-face { font-family: colour; src: url(c.ttf) }";
    private const string UseColourFont = "await document.fonts.load('40px colour'); const use = () => { x.font = '40px colour'; }; ";

    [Fact]
    public void A_colour_bitmap_glyph_draws_in_its_colours_under_the_transform_and_alpha()
    {
        Assert.Equal("255,0,0,255|255,0,0,255|255,0,0,128|255,0,0,128|255,0,0,255|true", Run(UseColourFont + """
            use(); x.fillStyle = 'blue'; x.fillText('A', 10, 50); console.log(at(30, 30));
            reset(); use(); x.scale(2, 1); x.fillText('A', 50, 50); console.log(at(170, 30));
            reset(); use(); x.globalAlpha = 0.5; x.fillText('A', 10, 50); console.log(at(30, 30));
            reset(); use(); x.fillStyle = 'rgba(0, 0, 255, 0.5)'; x.fillText('A', 10, 50); console.log(at(30, 30));
            reset(); use(); x.translate(100, 40); x.rotate(Math.PI / 2); x.fillText('A', -20, 12); console.log(at(100, 40));
            reset(); use(); x.fillText('a', 10, 50); x.fillText('A', 60, 50);
            console.log(at(80, 30) === '255,0,0,255' && x.getImageData(0, 0, 55, 80).data.some(v => v !== 0));
            """, ColourFont, Pictures()));
    }

    [Fact]
    public void A_colour_bitmap_glyph_is_measured_by_its_bitmap()
    {
        Assert.Equal("0,40,32,8", Run(UseColourFont + """
            use(); const m = x.measureText('A');
            console.log([m.actualBoundingBoxLeft, m.actualBoundingBoxRight, m.actualBoundingBoxAscent, m.actualBoundingBoxDescent].map(Math.round).join());
            """, ColourFont, Pictures()));
    }

    [Fact]
    public void A_colour_layer_glyph_draws_its_layers()
    {
        Assert.Equal("true,true,false", Run(UseColourFont + """
            use(); x.fillStyle = 'black'; x.fillText('A', 10, 50);
            const p = x.getImageData(0, 0, 200, 80).data; let red = false, blue = false, black = false;
            for (let i = 0; i < p.length; i += 4) if (p[i + 3] === 255) { red ||= p[i] === 255 && !p[i + 2]; blue ||= p[i + 2] === 255 && !p[i]; black ||= !p[i] && !p[i + 2]; }
            console.log([red, blue, black].join());
            """, ColourFont, Layers()));
    }

    // A packaged face with more tables, which the callback makes for the glyph of 'A'.
    private static byte[] WithTables(Func<FontFace, int, (string Tag, byte[] Data)[]> add)
    {
        using var source = Assembly.Load("OneRender.Fonts").GetManifestResourceStream("fonts/Liberation/LiberationSans-Regular.ttf")!;
        byte[] font = new byte[source.Length];
        source.ReadExactly(font);
        FontFace face = FontFace.Load(font, 0);
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4)); i++)
        {
            ReadOnlySpan<byte> record = font.AsSpan(12 + (16 * i), 16);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]), length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables[System.Text.Encoding.Latin1.GetString(record[..4])] = font[offset..(offset + length)];
        }

        foreach ((string tag, byte[] data) in add(face, face.GetGlyphIndex('A')))
        {
            tables[tag] = data;
        }

        var directory = new List<byte>(Bytes(U32(0x00010000), U16(tables.Count), new byte[6]));
        var body = new List<byte>();
        int start = 12 + (16 * tables.Count);
        foreach ((string tag, byte[] data) in tables)
        {
            directory.AddRange(Bytes(System.Text.Encoding.Latin1.GetBytes(tag), U32(0), U32(start + body.Count), U32(data.Length)));
            body.AddRange(data);
            body.AddRange(new byte[(4 - (data.Length % 4)) % 4]);
        }

        return [.. directory, .. body];
    }

    private static byte[] Bytes(params byte[][] parts) => [.. parts.SelectMany(p => p)];

    private static byte[] U16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
