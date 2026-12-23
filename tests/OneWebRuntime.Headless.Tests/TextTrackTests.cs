using System;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Text tracks: track elements and their WebVTT files, addTextTrack, and cues following playback.</summary>
public sealed partial class MediaElementTests
{
    private const string Subtitles =
        "WEBVTT header\r\nKind: captions\r\n\r\nNOTE not a cue\n\nSTYLE\n::cue { color: red }\n\n"
        + "one\n00:00.500 --> 00:01.500 line:-2 size:80% align:start\nHello <b>there</b>\nsecond line\n\n"
        + "00:00:02.000 --> 00:00:03.000 line:10%,end position:20%,line-left vertical:rl\nBye\n\n"
        + "bad\n00:00:0x.000 --> 00:00:04.000\nskipped\n\nshort\n00:03.200 --> 00:03.300\nShort\n";

    private static HeadlessPage OpenTracks(string body, Playback? playback)
    {
        var files = new MapResolver()
            .Add("/index.html", "<body><script>window.log = [];</script>" + body)
            .Add("/subs.vtt", Subtitles, "text/vtt")
            .Add("/other.vtt", "WEBVTT\n\n00:00.000 --> 00:09.000\nOther", "text/vtt")
            .Add("/bad.vtt", "not a subtitle file", "text/vtt")
            .Add("/a.webm", "media");
        var page = HeadlessPage.Load(new Uri(Pages.Root, "index.html"), new HeadlessOptions { Resolver = files, Playback = playback });
        page.RunUntilIdle();
        // On a busy machine the page can count as idle while a track is still on its way.
        for (int i = 0; i < 200 && Eval(page, "[...document.querySelectorAll('track')].some(t => t.readyState === 1)") == "true"; i++)
        {
            System.Threading.Thread.Sleep(50);
            page.RunUntilIdle();
        }
        return page;
    }

    [Fact]
    public void A_default_track_loads_its_cues()
    {
        using HeadlessPage page = OpenTracks(
            """
            <video><track default kind="captions" srclang="en" label="English" src="subs.vtt" onload="log.push('load')"></video>
            <script>var t = document.querySelector('track'), v = document.querySelector('video'); log.push(v.textTracks.length, t.track === v.textTracks[0], t.readyState);</script>
            """,
            null);
        Assert.Equal("1,true,1,load", Eval(page, "log.join()"));
        Assert.Equal("2,showing,captions,en,English", Eval(page, "[t.readyState, t.track.mode, t.track.kind, t.track.language, t.track.label].join()"));
        Assert.Equal(
            "one/0.5/1.5/-2/true/start/80/start/Hello <b>there</b>\nsecond line;"
            + "/2/3/10/false/end/100/center/Bye;short/3.2/3.3/auto/true/start/100/center/Short",
            Eval(page, "[...t.track.cues].map(c => [c.id, c.startTime, c.endTime, c.line, c.snapToLines, c.lineAlign, c.size, c.align, c.text].join('/')).join(';')"));
        Assert.Equal("rl,20,line-left,true,0", Eval(page, "(c => [c.vertical, c.position, c.positionAlign, c.track === t.track, t.track.activeCues.length].join())(t.track.cues[1])"));
        Run(page, "t.track.mode = 'disabled'");
        Assert.Equal("true,true", Eval(page, "[t.track.cues === null, t.track.activeCues === null].join()"));
    }

    [Fact]
    public void Cues_follow_playback()
    {
        var playback = new Playback();
        using HeadlessPage page = OpenTracks(
            """
            <video muted src="a.webm"><track default src="subs.vtt"></video>
            <script>var v = document.querySelector('video'), t = v.textTracks[0];
            document.querySelector('track').onload = () => {
              for (const c of t.cues) { c.onenter = () => log.push('enter ' + c.text.split(/\s/)[0]); c.onexit = () => log.push('exit ' + c.text.split(/\s/)[0]); }
              t.oncuechange = () => log.push('change ' + t.activeCues.length);
              v.play();
            };</script>
            """,
            playback);
        Player player = Assert.Single(playback.Players);
        string At(double time)
        {
            Eval(page, "log.length = 0");
            page.RunOnLoop(() => player.CurrentTime = time);
            page.AdvanceTime(100);
            return Eval(page, "log.join()");
        }

        Assert.Equal("", At(0.2));
        Assert.Equal("enter Hello,change 1", At(1));
        Assert.Equal("exit Hello,change 0", At(1.6));
        Assert.Equal("enter Bye,change 1", At(2.5));

        // A cue that began and ended between two looks is still reported when playback got there by itself, and not after a seek.
        Assert.Equal("exit Bye,enter Short,exit Short,change 0", At(3.5));
        Eval(page, "log.length = 0; v.currentTime = 1");
        page.AdvanceTime(100);
        Assert.Equal("enter Hello,change 1", Eval(page, "log.join()"));

        Eval(page, "t.cues[1].pauseOnExit = true");
        At(2.5);
        At(3.1);
        Assert.Equal("true", Eval(page, "v.paused"));
    }

    [Fact]
    public void A_track_of_another_origin_fails_without_crossorigin_and_so_does_a_file_that_is_no_WebVTT()
    {
        using HeadlessPage page = OpenTracks(
            """
            <video><track default src="https://other.test/subs.vtt" onerror="log.push('cross')"></video>
            <video><track default src="bad.vtt" onerror="log.push('bad')"></video>
            <video><track default onerror="log.push('empty')"></video>
            """,
            null);
        Assert.Equal("bad,cross,empty", Eval(page, "log.sort().join()"));
        Assert.Equal("3,0", Eval(page, "[document.querySelector('track').readyState, document.querySelector('track').track.cues.length].join()"));

        // Setting src loads again.
        Run(page, "var t = document.querySelector('track'); t.onload = () => log.push('load'); t.src = 'other.vtt'");
        Assert.Equal("2,1,Other", Eval(page, "[t.readyState, t.track.activeCues.length, t.track.activeCues[0].text].join()"));
    }

    [Fact]
    public void Tracks_are_listed_and_announced_and_scripts_can_add_their_own()
    {
        using HeadlessPage page = OpenTracks(
            """
            <template><video playsinline><track kind="captions" srclang="en" default></video></template>
            <script>
            var v = document.importNode(document.querySelector('template').content, true).querySelector('video');
            var list = v.textTracks;
            v.textTracks[0].mode = 'hidden';
            list.onaddtrack = e => log.push('add ' + e.track.kind);
            list.onremovetrack = e => log.push('remove ' + e.track.kind);
            list.onchange = () => log.push('change');
            var own = v.addTextTrack('metadata', 'mine');
            var cue = new VTTCue(0, Infinity, 'x'); cue.id = 'k';
            own.addCue(new VTTCue(5, 6, 'later'));
            own.addCue(cue);
            document.body.append(v);
            </script>
            """,
            null);
        Assert.Equal("add captions,change,add metadata", Eval(page, "log.join()"));
        Assert.Equal("2,hidden,mine,2,k,1,true", Eval(page, "[list.length, own.mode, own.label, own.cues.length, own.cues[0].id, own.activeCues.length, own.cues.getCueById('k') === cue].join()"));
        Run(page, "log.length = 0; own.removeCue(cue); v.querySelector('track').remove()");
        Assert.Equal("remove captions", Eval(page, "log.join()"));
        Assert.Equal("1,0,NotFoundError", Eval(page, "[list.length, own.activeCues.length, (() => { try { own.removeCue(cue) } catch (e) { return e.name } })()].join()"));
    }
}
