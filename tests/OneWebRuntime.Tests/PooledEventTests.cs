using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Layout;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public class PooledEventTests
{
    [Fact]
    public void Each_input_has_its_own_event_object_on_a_page_that_never_asked_for_layout()
    {
        var sync = new ManualSynchronizationContext();
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var factory = new OneRenderLayoutFactory { ViewportWidth = 800, ViewportHeight = 600, Fonts = OneRender.Image.FontProviders.CreateDefault() };
        var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = sync, Layout = factory };
        MutableDocument document = MutableDocument.Parse("<body style='margin:0;height:600px'></body>");
        var page = new ScriptingContext(host, new Uri("https://app.test/"), document);
        page.RunClassicScript("var seen = []; var kept = []; const h = e => { seen.push(e.clientX + ',' + e.clientY); kept.push(e) }; document.addEventListener('click', h); document.addEventListener('click', e => seen.push(e === kept.at(-1)))", "t.js");
        // The host makes the renderer's page and drives it itself.
        var input = new PageInput((OneRenderLayoutProvider)factory.Create(document, new Uri("https://app.test/")), clock);
        input.ClickAt(632, 346);
        input.ClickAt(20, 30);
        sync.RunUntilEmpty();
        Assert.Equal("632,346|true|20,30|true|632,346", page.Realm.Js.Evaluate("seen.join('|') + '|' + kept[0].clientX + ',' + kept[0].clientY", "r.js").AsString);
    }
}
