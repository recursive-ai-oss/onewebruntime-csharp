using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using VueApp;
using VueApp.Vue;
using Xunit;
using Element = RecursiveAI.OneWebRuntime.Dom.Element;

namespace RecursiveAI.OneWebRuntime.Samples.Tests;

/// <summary>The Vue sample window, headless: Vue's full browser build from npm renders the page, and C# creates Vue applications through the generated proxies.</summary>
public sealed class VueAppTests
{
    private static VueAppHost Start(bool production = false)
    {
        var app = VueAppHost.Start(headless: true, production: production);
        app.Mount();
        return app;
    }

    private static JsonNode Step(IReadOnlyList<string> lines, string label) =>
        JsonNode.Parse(lines.Single(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..])!;

    [Fact]
    public void C_sharp_creates_an_app_with_props_mounts_it_updates_a_ref_receives_an_emit_and_unmounts()
    {
        using var app = Start();
        Element container = app.Web.Document.GetElementById("csharp-root")!;
        var changes = new List<double>();

        // A Vue ref made in C#; the component shows it and writes to it.
        Ref<double, double> count = VueExports.Ref<double>();
        count.Value = 3;
        var props = new CounterProps { Label = "From C#", Step = 2, Model = count, OnChange = changes.Add };
        App<Element> vue = VueExports.CreateApp(AppModule.Counter, props.ToProperties());
        vue.Mount(container);
        app.Settle();
        Assert.Equal("From C# 3 +2", container.TextContent);

        // A click with the window's own input reaches Vue's listener, then the emitted event: a C# delegate.
        app.Click(container.QuerySelector("#counter-inc")!);
        Assert.Equal([5d], changes);
        Assert.Equal(5, count.Value);
        Assert.Equal("5", container.QuerySelector("#counter-value")!.TextContent);

        // A reactive update from C#: the ref's new value is rendered at the next flush.
        count.Value = 40;
        app.Settle();
        Assert.Equal("40", container.QuerySelector("#counter-value")!.TextContent);

        vue.Unmount();
        app.Settle();
        Assert.Null(container.FirstChild);
    }

    [Fact]
    public void Vue_renders_the_page_and_C_sharp_reads_the_same_DOM()
    {
        using var app = Start();
        JsonNode facts = app.Facts()!;
        Assert.Equal("Vue 3.5.47", facts["heading"]!.GetValue<string>());
        string[] fromScript = [.. facts["list"]!["rows"]!.AsArray().Select(r => r!["text"]!.GetValue<string>())];
        string[] fromCSharp = [.. app.Web.Document.QuerySelectorAll("#items li").Select(e => e.TextContent!)];
        Assert.Equal(["1. Alpha", "2. Bravo", "3. Charlie", "4. Delta"], fromScript);
        Assert.Equal(fromScript, fromCSharp);
        Assert.Equal("Remote: one, two, three", facts["list"]!["fetched"]!.GetValue<string>());
    }

    [Fact]
    public void The_tour_drives_every_directive_with_real_input()
    {
        using var app = Start();
        IReadOnlyList<string> lines = Tour.Run(app);

        // v-model.trim, key modifiers, the form's submit.prevent
        JsonNode form = Step(lines, "Enter")["form"]!;
        Assert.Equal("Ada", form["name"]!.GetValue<string>());
        Assert.Equal("submitted Ada", form["submitted"]!.GetValue<string>());
        Assert.Equal("outer 0 inner 0 once 0 prevented 0 keys enter", Step(lines, "Enter")["events"]!["clicks"]!.GetValue<string>());
        // checkbox, select, multiple select, radio, textarea, .number.lazy
        form = Step(lines, "submitted")["form"]!;
        Assert.Equal("Ada | agreed | blue | a+c | s", form["summary"]!.GetValue<string>());
        Assert.Equal("9 number", form["notesLength"]!.GetValue<string>());

        // keyed list: reorder keeps each row's element (data-uid travels with the item), filtering removes rows
        string[] ids(string label) => [.. Step(lines, label)["list"]!["rows"]!.AsArray().Select(r => r!["uid"]!.GetValue<string>())];
        Assert.Equal(["2", "4"], ids("filtered"));
        Assert.Equal(["6", "4", "7", "2"], ids("reversed"));
        Assert.Equal(["4", "7", "2", "6"], ids("rotated"));

        // Teleport, Transition (the element is gone once the CSS transition ended), KeepAlive, Suspense, provide/inject, errorCaptured
        Assert.Equal("teleported", Step(lines, "portal shown")["toggles"]!["inPortal"]!.GetValue<string>());
        Assert.Null(Step(lines, "fade left")["toggles"]!["fader"]);
        Assert.Equal("A 2", Step(lines, "back to tab A")["toggles"]!["tab"]!.GetValue<string>());
        Assert.Equal("Loading…", Step(lines, "suspense pending")["toggles"]!["suspense"]!["fallback"]!.GetValue<string>());
        Assert.Equal("Remote: 3 items", Step(lines, "suspense resolved")["toggles"]!["suspense"]!["remote"]!.GetValue<string>());
        Assert.Equal("badge:dark", Step(lines, "theme flipped")["context"]!["badge"]!.GetValue<string>());
        Assert.Equal("Caught: boom", Step(lines, "boundary caught")["context"]!["boundary"]!["error"]!.GetValue<string>());
        Assert.Equal("calm", Step(lines, "boundary cleared")["context"]!["boundary"]!["calm"]!.GetValue<string>());

        // modifiers: .stop keeps the outer handler quiet, .once runs once, .prevent keeps the link's navigation
        Assert.Equal("outer 1 inner 1 once 1 prevented 1 keys enter", Step(lines, "modifiers")["events"]!["clicks"]!.GetValue<string>());
        Assert.Equal("#unchanged", Step(lines, "modifiers")["events"]!["link"]!.GetValue<string>());

        // nextTick ordering: sync watcher, pre watcher, post watcher and updated hook in the flush, then promise jobs in the order queued
        Assert.Equal("sync 1 > watch sync > sync 2 > watch pre > watch post > updated > promise > microtask > nextTick", Step(lines, "order")["events"]!["order"]!.GetValue<string>());
    }

    [Fact]
    public void The_development_build_warns_through_the_console_and_the_production_build_does_not()
    {
        using (var dev = Start())
        {
            dev.Click(dev.Web.Document.QuerySelector("#toggle-strict")!);
            Assert.Contains(dev.Log, l => l.StartsWith("console.warn: [Vue warn]: Missing required prop: \"label\"", StringComparison.Ordinal));
        }
        using var prod = Start(production: true);
        prod.Click(prod.Web.Document.QuerySelector("#toggle-strict")!);
        Assert.DoesNotContain(prod.Log, l => l.Contains("Vue warn", StringComparison.Ordinal) || l.Contains("development build", StringComparison.Ordinal));
        Assert.Equal("Vue 3.5.47", prod.Facts()!["heading"]!.GetValue<string>());
    }

    [Fact]
    public void The_bundler_build_runs_with_its_environment_flags_folded_at_build_time()
    {
        // Vue's esm-bundler build reads process.env.NODE_ENV and feature flags the way an app built with a bundler would; the npm step folds them.
        using var app = Start();
        app.Web.RunScript("import('vue/dist/vue.runtime.esm-bundler.js').then(V => { const el = document.createElement('div'); el.id = 'bundled'; document.getElementById('csharp-root').appendChild(el); V.createApp({ render: () => V.h('p', { id: 'bundled-text' }, 'bundled ' + (V.version)) }).mount(el); window.__bundled = true; })", "bundled.js");
        app.Pump(() => app.Web.Document.GetElementById("bundled-text") is not null);
        Assert.Equal("bundled 3.5.47", app.Web.Document.GetElementById("bundled-text")!.TextContent);
    }
}
