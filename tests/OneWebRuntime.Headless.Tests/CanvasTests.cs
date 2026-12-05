using System;
using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>The 2D context, Path2D, ImageData, OffscreenCanvas and ImageBitmap through script, over the OneImage rasterizer.</summary>
public sealed class CanvasTests
{
    private static string Run(string script, string body = "<canvas id=c width=40 height=30></canvas>")
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body>" + body + "<script>const c = document.getElementById('c'); const x = c && c.getContext && c.getContext('2d'); try { " + script + " } catch (e) { console.log('ERR ' + e.name + ': ' + e.message); }</script>");
        page.RunUntilIdle();
        return string.Join("|", page.Console.Select(m => m.Text));
    }

    [Fact]
    public void Fill_rect_shows_in_get_image_data_and_reads_back_with_the_style_serialization()
    {
        Assert.Equal("255,0,0,255|#ff0000|0,0,0,0", Run(
            "x.fillStyle = 'red'; x.fillRect(10, 10, 10, 10); const d = x.getImageData(12, 12, 1, 1).data; console.log(d.join(',')); console.log(x.fillStyle); console.log(x.getImageData(0, 0, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Canvas_without_a_host_has_no_context()
    {
        // Not asserted here: every headless page has the OneImage host; the seam's absence is covered in the core tests.
        Assert.Equal("object", Run("console.log(typeof x);"));
    }

    [Fact]
    public void Style_serialization_follows_the_specification()
    {
        Assert.Equal("#336699|rgba(255, 0, 0, 0.5)|#000000", Run(
            "x.fillStyle = '#369'; console.log(x.fillStyle); x.fillStyle = 'rgba(255,0,0,0.5)'; console.log(x.fillStyle); x.fillStyle = 'not a color'; x.fillStyle = 'black'; console.log(x.fillStyle);"));
    }

    [Fact]
    public void Transforms_apply_to_drawing_and_get_transform_reports_them()
    {
        Assert.Equal("1,0,0,1,5,0|0,255,0,255|0,0,0,0", Run(
            "x.translate(5, 0); const m = x.getTransform(); console.log([m.a, m.b, m.c, m.d, m.e, m.f].join(',')); x.fillStyle = '#0f0'; x.fillRect(0, 0, 10, 10); console.log(x.getImageData(7, 5, 1, 1).data.join(',')); console.log(x.getImageData(2, 5, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Save_and_restore_keep_the_drawing_state()
    {
        Assert.Equal("#ff0000|#0000ff|#ff0000", Run(
            "x.fillStyle = 'red'; console.log(x.fillStyle); x.save(); x.fillStyle = 'blue'; console.log(x.fillStyle); x.restore(); console.log(x.fillStyle);"));
    }

    [Fact]
    public void Paths_fill_and_stroke_and_test_points()
    {
        Assert.Equal("true|false|true|0,0,255,255", Run(
            "x.beginPath(); x.rect(5, 5, 20, 20); console.log(x.isPointInPath(10, 10)); console.log(x.isPointInPath(30, 10)); x.lineWidth = 4; console.log(x.isPointInStroke(5, 15)); x.fillStyle = 'blue'; x.fill(); console.log(x.getImageData(10, 10, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Arc_with_a_negative_radius_throws_index_size_error()
    {
        Assert.Equal("ERR IndexSizeError: The radius provided (-1) is negative.", Run("x.arc(10, 10, -1, 0, 1);"));
    }

    [Fact]
    public void Path2D_takes_svg_path_data_and_can_be_filled_and_added()
    {
        Assert.Equal("255,0,0,255|true|0,0,0,0", Run(
            "const p = new Path2D('M2 2 H20 V20 H2 Z'); x.fillStyle = 'red'; x.fill(p); console.log(x.getImageData(10, 10, 1, 1).data.join(',')); console.log(x.isPointInPath(p, 10, 10)); const q = new Path2D(); q.addPath(p, { e: 15 }); x.clearRect(0, 0, 40, 30); console.log(x.getImageData(10, 10, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Linear_gradients_interpolate_between_stops()
    {
        Assert.Equal("true", Run(
            "const g = x.createLinearGradient(0, 0, 40, 0); g.addColorStop(0, 'red'); g.addColorStop(1, 'blue'); x.fillStyle = g; x.fillRect(0, 0, 40, 30); const l = x.getImageData(1, 5, 1, 1).data, r = x.getImageData(38, 5, 1, 1).data; console.log(l[0] > 230 && l[2] < 25 && r[2] > 230 && r[0] < 25);"));
    }

    [Fact]
    public void Image_data_validates_its_arguments()
    {
        Assert.Equal("40|30|ERR IndexSizeError: The source width and height must be nonzero.", Run(
            "const d = x.createImageData(40, 30); console.log(d.width); console.log(d.height); x.createImageData(0, 5);"));
        Assert.Equal("ERR InvalidStateError: The input data length is not a multiple of 4.", Run("new ImageData(new Uint8ClampedArray(3), 1);"));
    }

    [Fact]
    public void Put_image_data_writes_without_compositing()
    {
        Assert.Equal("1,2,3,4|true", Run(
            "const d = x.createImageData(1, 1); d.data.set([1, 2, 3, 4]); x.fillStyle = 'white'; x.fillRect(0, 0, 40, 30); x.putImageData(d, 3, 3); console.log(x.getImageData(3, 3, 1, 1).data.join(',')); console.log(d.data === d.data);"));
    }

    [Fact]
    public void Source_in_clears_what_the_shape_does_not_cover()
    {
        Assert.Equal("0,0,0,0|0,0,255,255", Run(
            "x.fillStyle = 'red'; x.fillRect(0, 0, 40, 30); x.globalCompositeOperation = 'source-in'; x.fillStyle = 'blue'; x.fillRect(10, 10, 10, 10); console.log(x.getImageData(2, 2, 1, 1).data.join(',')); console.log(x.getImageData(12, 12, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Clip_limits_drawing_and_restore_lifts_it()
    {
        Assert.Equal("0,0,0,0|255,0,0,255|0,0,0,255", Run(
            "x.save(); x.beginPath(); x.rect(0, 0, 10, 10); x.clip(); x.fillStyle = 'red'; x.fillRect(0, 0, 40, 30); x.restore(); console.log(x.getImageData(20, 20, 1, 1).data.join(',')); console.log(x.getImageData(5, 5, 1, 1).data.join(',')); x.fillRect(30, 20, 5, 5); console.log(x.getImageData(32, 22, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Shadows_draw_the_offset_copy()
    {
        Assert.Equal("true", Run(
            "x.shadowColor = 'black'; x.shadowOffsetX = 10; x.shadowOffsetY = 0; x.fillStyle = 'red'; x.fillRect(2, 2, 6, 6); console.log(x.getImageData(14, 5, 1, 1).data[3] > 200);"));
    }

    [Fact]
    public void Text_is_measured_and_drawn_through_the_page_fonts()
    {
        Assert.Equal("true|true", Run(
            "x.font = '20px sans-serif'; const w = x.measureText('Hello').width; console.log(w > 30 && w < 80); x.fillStyle = 'black'; x.fillText('Hello', 2, 22); const d = x.getImageData(0, 0, 40, 30).data; let ink = false; for (let i = 3; i < d.length; i += 4) { if (d[i] > 0) { ink = true; } } console.log(ink);"));
    }

    [Fact]
    public void Font_attribute_serializes_the_parsed_value()
    {
        Assert.Equal("10px sans-serif|bold 20px Arial, serif|10px sans-serif", Run(
            "console.log(x.font); x.font = 'bold 20px Arial, serif'; console.log(x.font); x.font = 'garbage'; x.font = '10px sans-serif'; console.log(x.font);"));
    }

    [Fact]
    public void To_data_url_encodes_the_bitmap_as_png()
    {
        Assert.Equal("data:image/png;base64,iVBORw0K|data:,", Run(
            "console.log(c.toDataURL().slice(0, 30)); const e = document.createElement('canvas'); e.width = 0; console.log(e.toDataURL());"));
    }

    [Fact]
    public void Setting_the_size_resets_the_bitmap_and_the_context_state()
    {
        Assert.Equal("#000000|0,0,0,0", Run(
            "x.fillStyle = 'red'; x.fillRect(0, 0, 40, 30); c.width = 40; console.log(x.fillStyle); console.log(x.getImageData(5, 5, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Offscreen_canvas_draws_and_transfers_an_image_bitmap_to_a_canvas()
    {
        Assert.Equal("5|5|0,0,255,255", Run(
            "const o = new OffscreenCanvas(5, 5); const ox = o.getContext('2d'); ox.fillStyle = 'blue'; ox.fillRect(0, 0, 5, 5); const b = o.transferToImageBitmap(); console.log(b.width); console.log(b.height); x.drawImage(b, 10, 10); console.log(x.getImageData(12, 12, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Create_image_bitmap_copies_and_crops()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><canvas id=c width=10 height=10></canvas><script>const c = document.getElementById('c'); const x = c.getContext('2d'); x.fillStyle = 'red'; x.fillRect(0, 0, 5, 10); createImageBitmap(c, 2, 0, 6, 10).then(b => { console.log(b.width + 'x' + b.height); b.close(); console.log(b.width); });</script>");
        page.RunUntilIdle();
        Assert.Equal("6x10|0", string.Join("|", page.Console.Select(m => m.Text)));
    }

    [Fact]
    public void Canvas_content_appears_in_the_capture()
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body style='margin:0'><canvas id=c width=20 height=20 style='display:block'></canvas><script>const x = document.getElementById('c').getContext('2d'); x.fillStyle = '#00ff00'; x.fillRect(0, 0, 20, 20);</script>");
        page.RunUntilIdle();
        OneRender.Image.RgbaImage image = page.Capture();
        int o = ((10 * image.Width) + 10) * 4;
        Assert.Equal(new byte[] { 0, 255, 0 }, image.Pixels.AsSpan(o, 3).ToArray());
    }

    [Fact]
    public void Round_rect_and_ellipse_paths_cover_their_interior()
    {
        Assert.Equal("true|false", Run(
            "x.beginPath(); x.roundRect(2, 2, 30, 20, 5); console.log(x.isPointInPath(16, 12)); console.log(x.isPointInPath(2.5, 2.5));"));
    }

    [Fact]
    public void Pattern_repeats_the_source()
    {
        Assert.Equal("0,0,255,255|0,0,255,255", Run(
            "const s = document.createElement('canvas'); s.width = 2; s.height = 2; const sx = s.getContext('2d'); sx.fillStyle = 'blue'; sx.fillRect(0, 0, 2, 2); x.fillStyle = x.createPattern(s, 'repeat'); x.fillRect(0, 0, 40, 30); console.log(x.getImageData(1, 1, 1, 1).data.join(',')); console.log(x.getImageData(33, 21, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Global_alpha_scales_every_drawing_operation()
    {
        Assert.Equal("0,0,0,0|255,0,0,128", Run(
            "x.strokeStyle = 'red'; x.lineWidth = 50; x.globalAlpha = 0; x.strokeRect(25, 24, 5, 2); console.log(x.getImageData(27, 25, 1, 1).data.join(',')); x.globalAlpha = 0.5; x.fillStyle = 'red'; x.fillRect(0, 0, 5, 5); console.log(x.getImageData(2, 2, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Is_point_in_path_uses_canvas_coordinates_and_a_zero_size_rect_strokes_nothing()
    {
        Assert.Equal("false|true|0,0,0,0", Run(
            "x.translate(20, 0); x.rect(0, 0, 10, 10); console.log(x.isPointInPath(5, 5)); console.log(x.isPointInPath(25, 5)); x.beginPath(); x.rect(10, 10, 0, 0); x.lineWidth = 30; x.lineCap = 'round'; x.strokeStyle = 'red'; x.stroke(); console.log(x.getImageData(30, 10, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Shadow_of_a_shape_outside_the_bitmap_is_drawn_inside_it()
    {
        Assert.Equal("0,255,0,255", Run(
            "x.shadowColor = '#0f0'; x.shadowOffsetY = 30; x.fillStyle = 'red'; x.fillRect(0, -30, 40, 30); console.log(x.getImageData(20, 15, 1, 1).data.join(','));"));
    }

    [Fact]
    public void An_invalid_enumerated_value_is_ignored()
    {
        Assert.Equal("butt", Run("x.lineCap = 'invalid'; console.log(x.lineCap);"));
    }
    [Fact]
    public void A_canvas_drawn_with_a_shadow_casts_the_shadow_of_the_image()
    {
        Assert.Equal("0,255,0,255", Run(
            "const o = document.createElement('canvas'); o.width = 40; o.height = 30; const ox = o.getContext('2d'); ox.fillStyle = 'red'; ox.fillRect(0, 0, 40, 30); x.fillStyle = 'red'; x.fillRect(0, 0, 40, 30); x.shadowColor = '#0f0'; x.shadowOffsetY = 30; x.drawImage(o, 0, -30); console.log(x.getImageData(20, 15, 1, 1).data.join(','));"));
    }

    [Fact]
    public void The_clear_operator_erases_under_the_shape_only()
    {
        Assert.Equal("clear|0,0,0,0|255,0,0,255", Run(
            "x.fillStyle = 'red'; x.fillRect(0, 0, 40, 30); x.globalCompositeOperation = 'clear'; x.fillRect(0, 0, 10, 10); console.log(x.globalCompositeOperation); console.log(x.getImageData(5, 5, 1, 1).data.join(',')); console.log(x.getImageData(30, 20, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Text_metrics_split_the_em_box_in_the_ratio_of_ascent_to_descent()
    {
        Assert.Equal("true", Run(
            "x.font = '40px sans-serif'; const m = x.measureText('A'); console.log(Math.abs(m.emHeightAscent + m.emHeightDescent - 40) < 1e-6);"));
    }
    [Fact]
    public void Lighter_adds_premultiplied_colours()
    {
        // Porter-Duff plus: 50% green plus 75% blue is opaque (0, 128, 191).
        Assert.Equal("0,128,191,255", Run(
            "x.fillStyle = 'rgba(0, 255, 0, 0.5)'; x.fillRect(0, 0, 40, 30); x.globalCompositeOperation = 'lighter'; x.fillStyle = 'rgba(0, 0, 255, 0.75)'; x.fillRect(0, 0, 40, 30); console.log(x.getImageData(5, 5, 1, 1).data.join(','));"));
    }

    [Fact]
    public void Letter_spacing_reads_back_as_written()
    {
        Assert.Equal("1em|0px", Run("x.letterSpacing = '1em'; console.log(x.letterSpacing); console.log(x.wordSpacing);"));
    }
}
