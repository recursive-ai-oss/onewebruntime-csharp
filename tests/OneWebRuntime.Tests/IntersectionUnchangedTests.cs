using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Observers;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Intersections are computed again only when layout, scrolling or the targets changed.</summary>
public sealed class IntersectionUnchangedTests
{
    private const string Page = """
        <!doctype html><style>body { margin: 0 } #t, #u { width: 100px; height: 100px } #top { height: 700px } .high { height: 0 !important }</style>
        <div id=top></div><div id=t></div><div id=u></div>
        """;

    [Fact]
    public void An_unchanged_page_is_not_computed_again()
    {
        var env = new LayoutEnv(Page);
        var seen = new List<bool>();
        var observer = new IntersectionObserver((entries, _) =>
        {
            foreach (var e in entries)
            {
                seen.Add(e.IsIntersecting);
            }
        });
        env.Task(() => observer.Observe(env.Id("t")));
        env.Frame();
        var services = env.Document.Ctx.Services;
        long computed = services.IntersectionUpdates;
        Assert.Equal([false], seen);
        for (int i = 0; i < 4; i++)
        {
            env.Task(() => env.Window.RequestAnimationFrame(_ => { }));
            env.Frame();
        }
        Assert.Equal(computed, services.IntersectionUpdates);

        // A scroll, a change of the tree and a new target are each looked at.
        env.Task(() => env.Window.ScrollTo(0, 150));
        env.Frame();
        env.Task(() => env.Window.ScrollTo(0, 0));
        env.Frame();
        env.Task(() => env.Id("top").SetAttribute("class", "high"));
        env.Frame();
        Assert.Equal([false, true, false, true], seen);
        env.Task(() => observer.Observe(env.Id("u")));
        env.Frame();
        Assert.Equal([false, true, false, true, true], seen);

        // An animation that ends out of view, and one that is cancelled, move the target without a change of the tree.
        env.Task(() => env.Page.Engine.Evaluate("window.a = document.getElementById('u').animate({ transform: ['translateY(0)', 'translateY(2000px)'] }, { duration: 40, fill: 'forwards' })"));
        for (int i = 0; i < 6; i++)
        {
            env.Frame();
        }
        Assert.Equal([false, true, false, true, true, false], seen);
        env.Task(() => env.Page.Engine.Evaluate("a.cancel()"));
        env.Frame();
        env.Frame();
        Assert.Equal([false, true, false, true, true, false, true], seen);
    }

    // Running, but with nothing to show yet.
    [Fact]
    public void Frames_of_an_animation_that_changes_nothing_are_not_observed()
    {
        var env = new LayoutEnv(Page + "<style>@keyframes turn { to { transform: rotate(90deg) } }#u { animation: turn 1s 100s infinite }</style>");
        var observer = new IntersectionObserver((_, _) => { });
        env.Task(() => observer.Observe(env.Id("t")));
        for (int i = 0; i < 3; i++)
        {
            env.Frame();
        }
        var services = env.Document.Ctx.Services;
        long computed = services.IntersectionUpdates;
        long version = services.Provider!.Version;
        for (int i = 0; i < 10; i++)
        {
            // The next frame is still asked for.
            Assert.True(env.Clock.HasPendingFrames);
            env.Frame();
        }
        Assert.Equal(computed, services.IntersectionUpdates);
        Assert.Equal(version, services.Provider!.Version);
    }

    // Transforms move boxes without a change of layout, so only the targets they move are looked at again.
    [Theory]
    [InlineData("#spin { animation: turn 1s linear infinite }")]
    [InlineData("#spin { animation: turn 1000s steps(2) infinite }")]
    public void An_endless_transform_animation_elsewhere_computes_nothing(string animation)
    {
        var env = new LayoutEnv(Page + "<div id=spin>x</div><style>#spin { position: fixed; top: 0; left: 400px; width: 20px } @keyframes turn { to { transform: rotate(360deg) } }" + animation + "</style>");
        var seen = new List<bool>();
        var observer = new IntersectionObserver((entries, _) =>
        {
            foreach (var e in entries)
            {
                seen.Add(e.IsIntersecting);
            }
        });
        env.Task(() => observer.Observe(env.Id("t")));
        env.Task(() => env.Page.Engine.Evaluate("for (let type of ['layout-shift', 'largest-contentful-paint']) new PerformanceObserver(() => {}).observe({ type })"));
        for (int i = 0; i < 4; i++)
        {
            env.Frame();
        }
        var services = env.Document.Ctx.Services;
        long computed = services.IntersectionUpdates;
        long walked = env.Page.Rendering.Walks;
        Assert.NotEqual(0, walked);
        for (int i = 0; i < 10; i++)
        {
            env.Frame();
        }
        Assert.Equal(computed, services.IntersectionUpdates);
        Assert.Equal(walked, env.Page.Rendering.Walks);

        // A transition that moves the target while the other animation goes on, up to its last frame.
        env.Task(() => env.Id("t").SetAttribute("style", "transition: transform 100ms; transform: translateY(-2000px)"));
        for (int i = 0; i < 2; i++)
        {
            env.Frame();
        }
        env.Task(() => env.Id("t").SetAttribute("style", "transition: transform 100ms; transform: translateY(-600px)"));
        for (int i = 0; i < 12; i++)
        {
            env.Frame();
        }
        Assert.True(seen[^1]);
    }

    [Fact]
    public void A_target_moved_by_an_animated_ancestor_is_reported()
    {
        var env = new LayoutEnv("""
            <!doctype html><style>body { margin: 0 } #t { width: 100px; height: 100px } #a { animation: slide 320ms linear forwards }
            @keyframes slide { from { transform: translateY(2000px) } to { transform: none } }</style><div id=a><div id=t></div></div>
            """);
        var seen = new List<bool>();
        var observer = new IntersectionObserver((entries, _) =>
        {
            foreach (var e in entries)
            {
                seen.Add(e.IsIntersecting);
            }
        });
        env.Task(() => observer.Observe(env.Id("t")));
        for (int i = 0; i < 24; i++)
        {
            env.Frame();
        }
        Assert.Equal([false, true], seen);
    }

    // A clipping parent slides one way and its child back: the target stays where it is while the clip uncovers or covers it.
    [Theory]
    [InlineData("normal", new[] { false, true })]
    [InlineData("reverse", new[] { true, false })]
    public void A_clip_that_moves_over_a_still_target_is_reported(string direction, bool[] expected)
    {
        var env = new LayoutEnv("""
            <!doctype html><style>body { margin: 0 } #c { width: 100px; height: 100px; overflow: hidden } #i, #t { width: 100px; height: 100px }
            #c { animation: a 320ms linear forwards } #i { animation: b 320ms linear forwards }
            @keyframes a { from { transform: translateX(-200px) } to { transform: none } }
            @keyframes b { from { transform: translateX(200px) } to { transform: none } }</style>
            <div id=c><div id=i><div id=t></div></div></div>
            """ + "<style>#c, #i { animation-direction: " + direction + " }</style>");
        var seen = new List<bool>();
        var observer = new IntersectionObserver((entries, _) =>
        {
            foreach (var e in entries)
            {
                seen.Add(e.IsIntersecting);
            }
        });
        env.Task(() => observer.Observe(env.Id("t")));
        for (int i = 0; i < 40; i++)
        {
            env.Frame();
        }
        Assert.Equal(expected, seen);
    }

    // The host draws only when asked to, and the renderer has no frames to ask for where nothing is rendered.
    [Fact]
    public void A_script_animation_of_an_element_that_is_not_rendered_finishes()
    {
        var env = new LayoutEnv("<!doctype html><div style='display: none'><div id=h></div></div>");
        env.Task(() => env.Page.Engine.Evaluate("var done = false; var a = document.getElementById('h').animate({ opacity: [0, 1] }, 300); a.finished.then(() => done = true)"));
        for (int i = 0; i < 40; i++)
        {
            env.Frame();
        }
        Assert.Equal("finished true", env.Page.Engine.Evaluate("a.playState + ' ' + done").ToString());
        Assert.False(env.Clock.HasPendingFrames);
    }
}
