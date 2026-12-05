using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class PromiseBridgeTests
{
    private static void Define(Env env, string name, HostFunction f)
    {
        JsRealm js = env.Page.Realm.Js;
        js.DefineData(js.Global, name, JsValue.FromObject(js.NewFunction(name, 1, f)), JsAttributes.Method);
    }

    /// <summary>
    /// The written expectation. A C# <c>await</c> of a script promise that was captured on the loop's context resumes at the place
    /// script's own <c>await</c> of that promise would (HTML §8.1.7.3: promise reactions are microtasks, queued in order), so the
    /// order equals that of this script with <c>watch</c> written as <c>async function watch(p) { await p; log('cs'); }</c>:
    /// start, end, m1, cs, m2, js-await, then the timer task.
    /// </summary>
    [Fact]
    public void C_sharp_await_and_script_promise_reactions_interleave_in_microtask_order()
    {
        var env = new Env();
        Define(env, "watch", (self, a) =>
        {
            _ = Watch(env, a[0]);
            return JsValue.Undefined;
        });
        env.Script("""
            log('start');
            Promise.resolve().then(() => log('m1'));
            watch(Promise.resolve(1));
            Promise.resolve().then(() => log('m2'));
            (async () => { await Promise.resolve(); log('js-await'); })();
            setTimeout(() => log('timeout'), 0);
            log('end');
            """);
        env.Tick(1);
        Assert.Equal(["start", "end", "m1", "cs", "m2", "js-await", "timeout"], env.Log);
    }

    private static async Task Watch(Env env, JsValue promise)
    {
        await env.Page.Bridge.ToTask(env.Page.Realm, promise);
        env.Log.Add("cs");
    }

    [Fact]
    public void A_C_sharp_continuation_that_calls_script_runs_its_jobs_in_the_same_checkpoint()
    {
        var env = new Env();
        Define(env, "watch", (self, a) =>
        {
            _ = Run(env, a[0]);
            return JsValue.Undefined;
        });
        env.Script("""
            watch(Promise.resolve());
            Promise.resolve().then(() => log('after'));
            setTimeout(() => log('timeout'), 0);
            """);
        env.Tick(1);
        Assert.Equal(["cs-before", "after", "from-cs-job", "timeout"], env.Log);

        static async Task Run(Env e, JsValue p)
        {
            await e.Page.Bridge.ToTask(e.Page.Realm, p);
            e.Log.Add("cs-before");
            e.Page.Realm.Js.Evaluate("Promise.resolve().then(() => log('from-cs-job'))");
        }
    }

    [Fact]
    public void A_task_returned_to_script_settles_on_the_loop_not_inside_the_call()
    {
        var env = new Env();
        var tcs = new TaskCompletionSource<int>();
        Define(env, "csTask", (_, _) => env.Page.Bridge.ToPromise(env.Page.Realm, tcs.Task, (_, v) => JsValue.FromNumber(v), TaskSource.Networking));
        env.Script("csTask().then(v => log('value', v)); log('called');");
        tcs.SetResult(42);
        Assert.Empty(env.Log.FindAll(l => l.StartsWith("value", StringComparison.Ordinal)));
        env.Run();
        Assert.Equal(["called", "value 42"], env.Log);
    }

    [Fact]
    public void A_dotnet_exception_rejects_with_an_Error_that_names_the_type_and_keeps_the_dotnet_stack()
    {
        var env = new Env();
        Define(env, "csFail", (_, _) => env.Page.Bridge.ToPromise(env.Page.Realm, ThrowingAsync(), TaskSource.Networking));
        env.Script("csFail().catch(e => log(e instanceof Error, e.message, e.stack.includes('ThrowingAsync')))");
        Assert.Single(env.Log);
        Assert.StartsWith("true InvalidOperationException: bad news", env.Log[0], StringComparison.Ordinal);
        Assert.EndsWith("true", env.Log[0], StringComparison.Ordinal);
    }

    private static async Task ThrowingAsync()
    {
        await Task.Yield();
        throw new InvalidOperationException("bad news");
    }

    [Fact]
    public void A_script_rejection_awaited_in_C_sharp_faults_the_task_with_the_script_error_and_its_stack()
    {
        var env = new Env();
        var all = new List<Exception>();
        Define(env, "watch", (self, a) =>
        {
            _ = Catch(env, a[0], all.Add);
            return JsValue.Undefined;
        });
        env.Script("""
            function explode() { throw new Error('js-bad'); }
            watch(Promise.resolve().then(() => explode()));
            watch(Promise.reject(42));
            """);
        env.Run();
        Assert.Equal(2, all.Count);
        Assert.Equal(42, Assert.IsType<JsRejectedException>(all[0]).Reason.AsNumber);
        JsException js = Assert.IsType<JsException>(all[1]);
        Assert.Contains("js-bad", js.Message, StringComparison.Ordinal);
        Assert.Contains("explode", (string)js.Data["JsStack"]!, StringComparison.Ordinal);

        static async Task Catch(Env e, JsValue p, Action<Exception> sink)
        {
            try
            {
                await e.Page.Bridge.ToTask(e.Page.Realm, p);
            }
            catch (Exception ex)
            {
                sink(ex);
            }
        }
    }

    [Fact]
    public void An_abort_signal_cancels_the_token_and_the_promise_rejects_with_the_reason_or_AbortError()
    {
        var env = new Env();
        using var source = new AbortSignalSource();
        Define(env, "slow", (_, _) => env.Page.Bridge.ToPromise(env.Page.Realm, Task.Delay(Timeout.Infinite, source.Token), TaskSource.Networking, source));
        env.Script("slow().catch(e => log(e.name, e.message))");
        Assert.Empty(env.Log);
        source.Abort(null);
        env.WaitAndRun();
        Assert.True(source.Token.IsCancellationRequested);
        Assert.Equal(["AbortError The operation was aborted."], env.Log);

        env.Log.Clear();
        using var reasoned = new AbortSignalSource();
        Define(env, "slow2", (_, _) => env.Page.Bridge.ToPromise(env.Page.Realm, Task.Delay(Timeout.Infinite, reasoned.Token), TaskSource.Networking, reasoned));
        env.Script("slow2().catch(e => log('reason', e))");
        reasoned.Abort(JsValue.FromString("because"));
        env.WaitAndRun();
        Assert.Equal(["reason because"], env.Log);
    }

    [Fact]
    public void A_cancellation_token_aborts_a_signal_and_a_wait_on_a_script_promise_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        using var signal = new AbortSignalSource(cts.Token);
        Assert.False(signal.Aborted);
        cts.Cancel();
        Assert.True(signal.Aborted);
        Assert.True(signal.Token.IsCancellationRequested);

        var env = new Env();
        using var wait = new CancellationTokenSource();
        Task<JsValue> pending = env.Page.Bridge.ToTask(env.Page.Realm, env.Page.Realm.Js.NewPromise().Value, wait.Token);
        wait.Cancel();
        Assert.True(pending.IsCanceled);
    }
}
