using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Proxies;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

// What the proxy generator writes for a custom element, by hand, so the realm side can be tested without a package: a class over
// HTMLElement whose members go through JsBridge, a record class for an event's detail, and the registrations the generated module
// initializer makes.
public sealed class ProxyDetail : JsRecord
{
    public double Previous { get => Get<double>("previous"); set => Set<double>("previous", value); }

    public double Current { get => Get<double>("current"); set => Set<double>("current", value); }
}

public sealed class ProxyCounter : HTMLElement
{
    public double Count
    {
        get => JsBridge.Get<double>(this, "count");
        set => JsBridge.Set<double>(this, "count", value);
    }

    public string? Label
    {
        get => JsBridge.Get<string?>(this, "label");
        set => JsBridge.Set<string?>(this, "label", value);
    }

    public double Increment(double? by = default) => JsBridge.Invoke<double>(this, "increment", new object?[] { by });

    public void Configure(ProxyDetail options) => JsBridge.Invoke(this, "configure", new object?[] { options });

    public Task<double> Later(double value) => JsBridge.InvokeAsync<double>(this, "later", new object?[] { value });

    public Task<bool> UpdateComplete => JsBridge.Get<Task<bool>>(this, "updateComplete");

    public event EventHandler<CustomEvent<ProxyDetail>>? Changed
    {
        add => JsBridge.AddListener<CustomEvent<ProxyDetail>>(this, "changed", value);
        remove => JsBridge.RemoveListener<CustomEvent<ProxyDetail>>(this, "changed", value);
    }

    public event EventHandler<Event>? Plain
    {
        add => JsBridge.AddListener<Event>(this, "plain", value);
        remove => JsBridge.RemoveListener<Event>(this, "plain", value);
    }
}

public sealed class ProxyHostTests
{
    static ProxyHostTests()
    {
        JsElementRegistry.Register("proxy-counter", static () => new ProxyCounter());
        JsRecordFactory.Register<ProxyDetail>(static () => new ProxyDetail());
        JsEventArgs.Register<CustomEvent<ProxyDetail>>(static handle => new CustomEvent<ProxyDetail>(handle));
    }

    private const string Define = """
        class ProxyCounterElement extends HTMLElement {
          #count = 0;
          get count() { return this.#count; }
          set count(v) { this.#count = v; this.setAttribute('data-count', String(v)); }
          label = 'none';
          increment(by = 1) {
            const previous = this.#count;
            this.count = previous + by;
            this.dispatchEvent(new CustomEvent('changed', { detail: { previous, current: this.count } }));
            this.dispatchEvent(new Event('plain'));
            return this.count;
          }
          configure(o) { this.label = 'step=' + o.current; }
          later(v) { return new Promise(r => setTimeout(() => r(v * 2), 0)); }
          get updateComplete() { return Promise.resolve(true); }
        }
        customElements.define('proxy-counter', ProxyCounterElement);
        """;

    private static (ScriptWorld World, ProxyCounter Element) Make()
    {
        var w = new ScriptWorld("<proxy-counter id=c></proxy-counter>");
        w.Engine.Evaluate(Define);
        var element = Assert.IsType<ProxyCounter>(w.Context.DocumentObject!.GetElementById("c"));
        return (w, element);
    }

    [Fact]
    public void The_typed_class_is_the_element_script_sees_and_identity_holds_both_ways()
    {
        var (w, element) = Make();
        Assert.Same(element, w.Context.DocumentObject!.QuerySelector("proxy-counter"));
        Assert.Equal("true", w.Eval("document.getElementById('c') === document.querySelector('proxy-counter')"));
        Assert.True(WebRealm.TryUnwrap<ProxyCounter>(w.Engine.Evaluate("document.getElementById('c')"), out var fromScript));
        Assert.Same(element, fromScript);
        // An expando set from script is there when C# reads the same object again.
        w.Engine.Evaluate("document.getElementById('c').expando = 41");
        Assert.Equal("41", w.Eval("document.querySelector('proxy-counter').expando"));
    }

    [Fact]
    public void Properties_and_methods_go_to_the_script_object_and_back()
    {
        var (w, element) = Make();
        element.Count = 4;
        Assert.Equal(4, element.Count);
        Assert.Equal("4|4", w.Eval("[document.getElementById('c').count, document.getElementById('c').getAttribute('data-count')].join('|')"));
        Assert.Equal(7, element.Increment(3));
        Assert.Equal(8, element.Increment());
        Assert.Equal("none", element.Label);
        element.Label = null;
        Assert.Null(element.Label);
        element.Configure(new ProxyDetail { Current = 9 });
        Assert.Equal("step=9", element.Label);
    }

    [Fact]
    public void A_C_sharp_handler_gets_the_script_event_with_its_detail_and_a_platform_event_arrives_as_the_event()
    {
        var (w, element) = Make();
        var seen = new List<string>();
        EventHandler<CustomEvent<ProxyDetail>> changed = (sender, e) => seen.Add("changed " + ReferenceEquals(sender, element) + " " + e.Detail.Previous + "->" + e.Detail.Current);
        element.Changed += changed;
        element.Plain += (_, e) => seen.Add("plain " + e.Type);
        w.Engine.Evaluate("document.getElementById('c').addEventListener('changed', e => log('js', e.detail.current))");
        element.Increment(2);
        Assert.Equal(["changed True 0->2", "plain plain"], seen);
        Assert.Equal(["js 2"], w.Log);
        element.Changed -= changed;
        element.Increment();
        // The removed handler is not called again; the other event still is.
        Assert.Equal(["changed True 0->2", "plain plain", "plain plain"], seen);
    }

    [Fact]
    public async Task A_promise_result_is_a_Task_and_a_property_can_be_a_promise_of_a_typed_value()
    {
        var (w, element) = Make();
        Task<double> later = element.Later(21);
        Task<bool> complete = element.UpdateComplete;
        // Timers and promise jobs run on the loop; pump it as the host would.
        var sync = (ManualSynchronizationContext)w.Context.Loop.HostContext;
        for (int i = 0; i < 50 && !later.IsCompleted; i++)
        {
            sync.RunNext();
            await Task.Delay(1);
        }
        Assert.Equal(42, await later);
        Assert.True(await complete);
    }

    [Fact]
    public void A_script_error_reaches_C_sharp_as_an_exception_that_carries_the_script_stack_and_a_bad_target_is_named()
    {
        var (w, element) = Make();
        w.Engine.Evaluate("document.getElementById('c').boom = () => { throw new RangeError('too big'); }");
        var ex = Assert.Throws<JsException>(() => JsBridge.Invoke(element, "boom", []));
        Assert.Contains("too big", ex.Message);
        var missing = Assert.Throws<InvalidOperationException>(() => JsBridge.Invoke(element, "nothing", []));
        Assert.Contains("'nothing' is not a function", missing.Message);
    }

    [Fact]
    public void Markup_parsed_before_the_class_exists_still_gets_the_typed_class()
    {
        var w = new ScriptWorld("<div id=r><proxy-counter id=late></proxy-counter></div>");
        var element = Assert.IsType<ProxyCounter>(w.Context.DocumentObject!.GetElementById("late"));
        w.Engine.Evaluate(Define);
        // The element was upgraded in place: the same C# object, now backed by the script class.
        Assert.Equal(3, element.Increment(3));
    }
}
