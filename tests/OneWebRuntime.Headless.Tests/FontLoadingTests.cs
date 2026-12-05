using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fonts;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

// CSS Font Loading 3 over the renderer's font faces: statuses, the loaded and ready promises, check() and load(), and the set's events.
public sealed class FontLoadingTests
{
    private static readonly byte[] s_font = OneRender.Fonts.DefaultFonts.Faces[0].ReadAllBytes();

    private static string FontPage(string src, string text = "hello") =>
        "<style>@font-face{font-family:Web;src:url(" + src + ")}p{font-family:Web,serif}</style><p>" + text + "</p>";

    private static string DataUrl(byte[] data) => "data:font/ttf;base64," + Convert.ToBase64String(data);

    [Fact]
    public async Task Ready_completes_after_the_first_rendering_update_and_status_is_loaded()
    {
        using HeadlessPage p = Pages.Open("<p>hi</p>");
        Assert.Equal(FontFaceSetLoadStatus.Loaded, p.Fonts.Status);
        Assert.False(p.Fonts.Ready.IsCompleted);
        p.RunUntilIdle();
        Assert.Same(p.Fonts, await p.Fonts.Ready);
        Assert.True(p.Fonts.Check("12px serif"));
        Assert.Equal(0u, p.Fonts.Size);
    }

    [Fact]
    public async Task A_page_face_that_text_needs_loads_and_the_set_reports_it()
    {
        using HeadlessPage p = Pages.Open(FontPage(DataUrl(s_font)));
        var log = new List<string>();
        p.Fonts.Loading += e => log.Add("loading");
        p.Fonts.Loadingdone += e => log.Add("done:" + ((FontFaceSetLoadEvent)e).Fontfaces.Count);
        p.Fonts.Loadingerror += e => log.Add("error");
        p.RunUntilIdle();
        await p.Fonts.Ready;
        FontFace face = Assert.Single(p.Fonts);
        Assert.Equal("Web", face.Family);
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.True(face.Loaded.IsCompletedSuccessfully);
        Assert.True(p.Fonts.Check("16px Web"));
        Assert.Equal(["loading", "done:1"], log);
    }

    [Fact]
    public async Task A_face_nothing_uses_stays_unloaded_until_load_asks_for_it()
    {
        using HeadlessPage p = Pages.Open("<style>@font-face{font-family:Web;src:url(" + DataUrl(s_font) + ")}</style><p>hi</p>");
        p.RunUntilIdle();
        await p.Fonts.Ready;
        FontFace face = Assert.Single(p.Fonts);
        Assert.Equal(FontFaceLoadStatus.Unloaded, face.Status);
        Assert.False(p.Fonts.Check("16px Web"));
        Assert.True(p.Fonts.Check("16px NoSuchFamily"));
        IReadOnlyList<FontFace> loaded = null!;
        p.RunOnLoop(() => { _ = p.Fonts.Load("16px Web").ContinueWith(t => loaded = t.Result); });
        p.RunUntilIdle(100);
        Assert.Same(face, Assert.Single(loaded));
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.True(p.Fonts.Check("16px Web"));
    }

    [Fact]
    public async Task A_broken_font_fails_the_face_fires_loadingerror_and_check_throws()
    {
        using HeadlessPage p = Pages.Open(FontPage("data:font/ttf;base64,AAAAAAAA"));
        var log = new List<string>();
        p.Fonts.Loadingerror += _ => log.Add("error");
        p.Fonts.Loadingdone += _ => log.Add("done");
        p.RunUntilIdle();
        await p.Fonts.Ready;
        FontFace face = Assert.Single(p.Fonts);
        Assert.Equal(FontFaceLoadStatus.Error, face.Status);
        DomException e = await Assert.ThrowsAsync<DomException>(() => face.Loaded);
        Assert.Equal("NetworkError", e.Name);
        Assert.Equal(["error"], log);
        Assert.Equal("NetworkError", Assert.Throws<DomException>(() => p.Fonts.Check("16px Web")).Name);
    }

    [Fact]
    public async Task A_face_made_from_font_data_loads_in_a_task_and_joins_the_set()
    {
        using HeadlessPage p = Pages.Open("<p>hi</p>");
        p.RunUntilIdle();
        var log = new List<string>();
        p.Fonts.Loading += _ => log.Add("loading");
        p.Fonts.Loadingdone += e => log.Add("done:" + ((FontFaceSetLoadEvent)e).Fontfaces[0].Family);
        FontFace face;
        using (p.Script.MakeCurrent())
        {
            face = new FontFace("Script", s_font, new FontFaceDescriptors { Weight = "700" });
        }
        Assert.Equal(FontFaceLoadStatus.Loading, face.Status);
        Assert.Equal("700", face.Weight);
        p.RunOnLoop(() => p.Fonts.Add(face));
        Assert.Equal(FontFaceSetLoadStatus.Loading, p.Fonts.Status);
        Assert.False(p.Fonts.Ready.IsCompleted);
        p.RunUntilIdle(100);
        await face.Loaded;
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.Equal(FontFaceSetLoadStatus.Loaded, p.Fonts.Status);
        await p.Fonts.Ready;
        Assert.Contains(face, p.Fonts);
        Assert.True(p.Fonts.Has(face));
        Assert.Equal(["loading", "done:Script"], log);
        Assert.True(p.Fonts.Delete(face));
        Assert.False(p.Fonts.Has(face));
    }

    [Fact]
    public async Task Font_data_that_is_not_a_font_errors_the_face_and_a_bad_descriptor_is_a_syntax_error()
    {
        using HeadlessPage p = Pages.Open("<p>hi</p>");
        p.RunUntilIdle();
        FontFace bad, badDescriptor;
        using (p.Script.MakeCurrent())
        {
            bad = new FontFace("Bad", new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            badDescriptor = new FontFace("X", s_font, new FontFaceDescriptors { Display = "sometimes" });
        }
        p.RunUntilIdle(100);
        Assert.Equal(FontFaceLoadStatus.Error, bad.Status);
        Assert.Equal("NetworkError", (await Assert.ThrowsAsync<DomException>(() => bad.Loaded)).Name);
        Assert.Equal(FontFaceLoadStatus.Error, badDescriptor.Status);
        Assert.Equal("SyntaxError", (await Assert.ThrowsAsync<DomException>(() => badDescriptor.Loaded)).Name);
    }

    [Fact]
    public async Task A_url_source_goes_through_the_resolver_when_load_is_called()
    {
        var files = new MapResolver();
        files.AddBytes("/f.ttf", s_font, "font/ttf");
        using HeadlessPage p = Pages.Open(files, "<p>hi</p>");
        p.RunUntilIdle();
        FontFace face;
        using (p.Script.MakeCurrent())
        {
            face = new FontFace("Remote", "url(/f.ttf)");
        }
        Assert.Equal(FontFaceLoadStatus.Unloaded, face.Status);
        p.RunOnLoop(() => { _ = face.Load(); });
        Assert.Equal(FontFaceLoadStatus.Loading, face.Status);
        p.RunUntil(() => face.Status != FontFaceLoadStatus.Loading, 1000);
        await face.Loaded;
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);

        FontFace missing;
        using (p.Script.MakeCurrent())
        {
            missing = new FontFace("Missing", "url(/nope.ttf)");
        }
        p.RunOnLoop(() => { _ = missing.Load(); });
        p.RunUntil(() => missing.Status != FontFaceLoadStatus.Loading, 1000);
        Assert.Equal(FontFaceLoadStatus.Error, missing.Status);
    }

    [Fact]
    public async Task Check_and_load_reject_a_font_that_is_not_a_shorthand()
    {
        using HeadlessPage p = Pages.Open("<p>hi</p>");
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => p.Fonts.Check("not a font")).Name);
        Assert.Equal("SyntaxError", (await Assert.ThrowsAsync<DomException>(() => p.Fonts.Load("bold"))).Name);
    }

    [Fact]
    public void Faces_from_page_rules_cannot_be_changed()
    {
        using HeadlessPage p = Pages.Open("<style>@font-face{font-family:Web;src:url(" + DataUrl(s_font) + ")}</style><p>hi</p>");
        p.RunUntilIdle();
        FontFace face = p.Fonts.First();
        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(() => face.Weight = "700").Name);
        Assert.False(p.Fonts.Delete(face));
    }
}
