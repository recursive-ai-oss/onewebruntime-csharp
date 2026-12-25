using System;
using System.Linq;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Web functions pages look for before they take a path: each answers as its specification says.</summary>
public sealed class SmallApiTests
{
    private static Env Run(string script)
    {
        var env = new Env(MutableDocument.Parse("<video id=v></video><div id=d></div>"));
        env.Script(script);
        return env;
    }

    private static void Expect(Env env, params string[] lines)
    {
        env.Run();
        Assert.Equal(lines, env.Log);
    }

    [Fact]
    public void Device_values_are_the_host_settings_and_neutral_by_default() => Expect(
        Run("""
            const c = navigator.connection;
            log(c === navigator.connection, c instanceof NetworkInformation, c.effectiveType, c.downlink, c.rtt, c.saveData);
            log(navigator.deviceMemory, navigator.doNotTrack, navigator.vibrate(100), navigator.vibrate([1, 2, 3]));
            navigator.getBattery().then(b => log(b.charging, b.chargingTime, b.dischargingTime, b.level));
            """),
        "true true 4g 10 50 false", "8 null false false", "true 0 Infinity 1");

    [Fact]
    public void Document_says_it_is_neither_prerendered_nor_able_to_show_picture_in_picture() => Expect(
        Run("""
            log(document.prerendering, 'onprerenderingchange' in document, document.pictureInPictureEnabled);
            document.exitPictureInPicture().catch(e => log(e.name));
            """),
        "false true false", "InvalidStateError");

    [Fact]
    public void Old_names_reach_the_same_functions()
    {
        var env = Run("""
            log(webkitURL === URL, WebKitCSSMatrix === DOMMatrix);
            const v = document.getElementById('v');
            log(v.srcObject);
            v.srcObject = null;
            try { v.srcObject = new Blob(); } catch (e) { log(e.name); }
            const id = webkitRequestAnimationFrame(() => log('never'));
            log(id > 0);
            webkitCancelAnimationFrame(id);
            """);
        env.Tick(100);
        Expect(env, "true true", "null", "TypeError", "true");
    }

    [Fact]
    public void Posted_tasks_run_by_priority_and_a_continuation_goes_first()
    {
        var env = Run("""
            const task = (name, options) => scheduler.postTask(() => { log(name); return name; }, options);
            task('background', { priority: 'background' });
            task('visible');
            task('blocking', { priority: 'user-blocking' }).then(v => log('got', v));
            scheduler.postTask(async () => { log('a'); await scheduler.yield(); log('b'); }, { priority: 'user-blocking' });
            scheduler.postTask(() => log('c'), { priority: 'user-blocking' });
            scheduler.postTask(() => Promise.resolve('adopted')).then(log);
            """);
        env.Run();
        Assert.Equal(["blocking", "got blocking", "a", "b", "c", "visible", "adopted", "background"], env.Log);
    }

    [Fact]
    public void Posted_tasks_wait_their_delay_abort_and_follow_their_signal()
    {
        var env = Run("""
            scheduler.postTask(() => log('late'), { delay: 20 });
            const stop = new AbortController();
            scheduler.postTask(() => log('never'), { signal: stop.signal }).catch(e => log(e.name));
            stop.abort();
            const controller = new TaskController({ priority: 'background' });
            controller.signal.onprioritychange = e => log('was', e.previousPriority, controller.signal.priority);
            scheduler.postTask(() => log('raised'), { signal: controller.signal });
            scheduler.postTask(() => log('visible'));
            controller.setPriority('user-blocking');
            log(controller.signal instanceof AbortSignal, TaskSignal.any([controller.signal]).priority);
            scheduler.postTask(() => { throw new Error('boom'); }).catch(e => log(e.message));
            """);
        env.Tick(50);
        Assert.Equal(["was background user-blocking", "true user-visible", "AbortError", "raised", "visible", "boom", "late"], env.Log);
    }

    [Fact]
    public void A_view_transition_runs_the_update_and_skips_the_animation()
    {
        var env = Run("""
            const t = document.startViewTransition(async () => { await null; log('update'); });
            log('started', document.activeViewTransition === t, t instanceof ViewTransition);
            t.ready.catch(e => log('ready', e.name));
            t.updateCallbackDone.then(() => log('done'));
            t.finished.then(() => log('finished'));
            document.startViewTransition({ types: ['slide'] }).types.forEach(x => log(x));
            """);
        env.Run();
        Assert.Equal(["started true true", "slide", "ready AbortError", "update", "done", "finished"], env.Log);
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void Locks_are_granted_in_order_and_released_when_the_callback_settles()
    {
        var env = Run("""
            let release;
            navigator.locks.request('a', lock => { log('first', lock.name, lock.mode); return new Promise(r => release = r); }).then(v => log('first gave', v));
            navigator.locks.request('a', { mode: 'shared' }, () => log('second'));
            navigator.locks.request('a', { ifAvailable: true }, lock => log('now', lock));
            navigator.locks.request('b', () => { throw new Error('boom'); }).catch(e => log(e.message));
            navigator.locks.request('-x', () => 0).catch(e => log(e.name));
            navigator.locks.query().then(s => log('held', s.held.map(l => l.name), 'pending', s.pending.map(l => l.mode)));
            """);
        env.Run();

        // The shared request for a waits behind the first; the others do not. What is asked together settles in no order a page sees.
        Assert.Equal(["NotSupportedError", "boom", "first a exclusive", "held a,b pending shared", "now null"], env.Log.Order(StringComparer.Ordinal));
        env.Log.Clear();
        env.Script("release(7)");
        Assert.Equal(["first gave 7", "second"], env.Log.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reporting_observer_can_be_made_and_has_no_reports() => Expect(
        Run("const o = new ReportingObserver(() => log('called'), { buffered: true }); o.observe(); log(o.takeRecords().length); o.disconnect();"),
        "0");

    [Fact]
    public void A_URL_pattern_matches_URLs_and_names_their_parts() => Expect(
        Run("""
            const p = new URLPattern({ pathname: '/books/:id(\\d+)', baseURL: 'https://a.test' });
            log(p.pathname, p.hostname, p.hasRegExpGroups, p.test('https://a.test/books/12'), p.test('https://a.test/books/x'));
            log(p.exec('https://a.test/books/12').pathname.groups.id);
            log(new URLPattern('https://*.a.test:8443/x?q').hostname);
            try { new URLPattern('/no-base'); } catch (e) { log(e.name); }
            """),
        "/books/:id(\\d+) a.test true true false", "12", "*.a.test", "TypeError");

    [Fact]
    public void Trusted_types_reach_sinks_and_eval_as_their_strings() => Expect(
        Run("""
            const p = trustedTypes.createPolicy('a', { createHTML: (s, x) => s + x, createScript: s => s, createScriptURL: s => s });
            const html = p.createHTML('<b>', 'bold');
            const d = document.getElementById('d');
            d.innerHTML = html;
            log(d.firstChild.localName, trustedTypes.isHTML(html), trustedTypes.isHTML('<b>'), html instanceof TrustedHTML, String(html), JSON.stringify(html));
            log(eval(p.createScript('1 + 1')), p.createScriptURL('https://a.test/x.js'), trustedTypes.getPropertyType('SCRIPT', 'src'), trustedTypes.getAttributeType('div', 'onclick'));
            trustedTypes.createPolicy('default', {});
            try { trustedTypes.createPolicy('default', {}); } catch (e) { log(e.name, trustedTypes.defaultPolicy.name); }
            try { trustedTypes.defaultPolicy.createHTML('x'); } catch (e) { log(e.name); }
            """),
        "b true false true <b>bold \"<b>bold\"", "2 https://a.test/x.js TrustedScriptURL TrustedScript", "TypeError default", "TypeError");

    [Fact]
    public void Capture_and_screen_requests_are_refused_as_without_a_device()
    {
        var env = Run("""
            const says = p => p.then(v => log('resolved', v.length), e => log(e.name));
            says(navigator.mediaDevices.enumerateDevices());
            says(navigator.mediaDevices.getUserMedia({ audio: true }));
            says(navigator.mediaDevices.getUserMedia());
            says(navigator.wakeLock.request('screen'));
            log(MediaRecorder.isTypeSupported('video/webm'));
            """);
        env.Run();
        Assert.Equal(["NotAllowedError", "NotFoundError", "TypeError", "false", "resolved 0"], env.Log.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Speech_has_no_voice_and_a_media_session_keeps_what_it_is_told() => Expect(
        Run("""
            const u = new SpeechSynthesisUtterance('hello');
            u.onerror = e => log(e.type, e.error, e.utterance === u, u.text, u.rate);
            log(speechSynthesis.getVoices().length, speechSynthesis.speaking);
            speechSynthesis.speak(u);
            const s = navigator.mediaSession;
            s.metadata = new MediaMetadata({ title: 't', artwork: [{ src: 'a.png' }] });
            s.playbackState = 'playing';
            s.setActionHandler('play', () => {});
            log(s.metadata.title, s.metadata.artwork[0].src, s.playbackState);
            try { s.setPositionState({ duration: 1, position: 2 }); } catch (e) { log(e.name); }
            """),
        "0 false", "t a.png playing", "TypeError", "error synthesis-unavailable true hello 1");

    [Fact]
    public void A_rejection_from_a_callback_is_handled_by_who_asked()
    {
        var env = Run("navigator.locks.request('a', () => Promise.reject('no')).catch(e => log('caught', e));");
        env.Run();
        Assert.Equal(["caught no"], env.Log);
        Assert.Empty(env.Console.Messages);
    }
}
