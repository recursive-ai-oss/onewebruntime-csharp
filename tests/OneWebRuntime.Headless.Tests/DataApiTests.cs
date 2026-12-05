using System.Linq;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Minimized cases for behaviours the data-API conformance work fixed: the headless clock waiting for work finished elsewhere, stream callbacks' this, AbortSignal.reason and hyperlink decomposition.</summary>
public sealed class DataApiTests
{
    private static string Log(HeadlessPage page) => string.Join(",", page.Console.Select(m => m.Text));

    private static string Run(string script)
    {
        using HeadlessPage page = Pages.Open("<!doctype html><body><script>" + script + "</script>");
        page.RunUntilIdle();
        return Log(page);
    }

    [Fact]
    public void A_timer_does_not_overtake_a_promise_whose_task_finished_on_another_thread()
    {
        // The blob read completes on the pool; the clock must not jump to the timer before its settlement is queued.
        Assert.Equal("blob,timer", Run("new Blob(['hello']).arrayBuffer().then(b => console.log('blob')); setTimeout(() => console.log('timer'), 1000);"));
    }

    [Fact]
    public void Stream_source_callbacks_run_with_the_source_object_as_this()
    {
        Assert.Equal("true,true", Run("const src = { start() { console.log(this === src); }, pull() { console.log(this === src); } }; new ReadableStream(src);"));
    }

    [Fact]
    public void A_reader_closed_promise_is_the_same_object_each_time()
    {
        Assert.Equal("true", Run("const r = new ReadableStream().getReader(); console.log(r.closed === r.closed);"));
    }

    [Fact]
    public void AbortSignal_reason_is_undefined_until_aborted_and_keeps_null()
    {
        Assert.Equal("undefined,null,AbortError,x", Run(
            "const a = new AbortController(); console.log(String(a.signal.reason)); const n = new AbortController(); n.abort(null); console.log(String(n.signal.reason));" +
            "console.log(AbortSignal.abort().reason.name); const c = new AbortController(); c.abort('x'); console.log(c.signal.reason);"));
    }

    [Fact]
    public void Hyperlink_setters_use_the_URL_parser()
    {
        Assert.Equal("http://example.com:81/c%20d?q#h,/c%20d,?q,#h,81", Run(
            "const a = document.createElement('a'); a.href = 'http://example.com/a/b?x#y'; a.pathname = '/c d'; a.search = 'q'; a.hash = 'h'; a.port = '81';" +
            "console.log([a.href, a.pathname, a.search, a.hash, a.port].join(','));"));
    }

    [Fact]
    public void An_omitted_IndexedDB_key_is_absent_not_undefined()
    {
        Assert.Equal("1", Run(
            "const o = indexedDB.open('k', 1); o.onupgradeneeded = () => { const s = o.result.createObjectStore('s', { keyPath: 'id' }); const r = s.put({ id: 1 }); r.onsuccess = () => console.log(String(r.result)); };"));
    }
}
