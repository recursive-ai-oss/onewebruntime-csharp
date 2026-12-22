using RecursiveAI.OneEcma;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>HTML "clean up after running script": a listener the platform calls while other script is on the stack is followed by no checkpoint.</summary>
public class ReentrantCheckpointTests
{
    private const string Body = """
        Promise.resolve().then(() => log('micro'));
        const x = new XMLHttpRequest();
        x.onload = () => log('load');
        x.open('GET', 'data:,a', false);
        x.send();
        const t = new EventTarget();
        t.addEventListener('e', () => log('listener'));
        t.dispatchEvent(new Event('e'));
        log('after');
        """;

    [Theory]
    [InlineData("script")]
    [InlineData("setTimeout(function () {BODY}, 0)")]
    [InlineData("setTimeout(`BODY`, 0)")]
    [InlineData("requestIdleCallback(() => {BODY})")]
    [InlineData("requestAnimationFrame(() => {BODY})")]
    public void No_checkpoint_runs_while_script_is_on_the_stack(string entry)
    {
        var env = new LayoutEnv("<p>x</p>");
        var log = new System.Collections.Generic.List<string>();
        env.Page.MainWorld.AddFunction("log", 1, (_, a) =>
        {
            log.Add(a[0].AsString);
            return JsValue.Undefined;
        });
        env.Task(() => env.Page.RunClassicScript(entry == "script" ? Body : entry.Replace("BODY", Body), "t.js"));
        env.Frame();
        env.Frame();
        Assert.Equal("load listener after micro", string.Join(' ', log));
        Assert.Empty(env.Console.Messages);
    }

    [Fact]
    public void A_host_evaluating_on_the_engine_directly_gets_no_checkpoint_inside_the_script()
    {
        var env = new LayoutEnv("<p>x</p>");
        var log = new System.Collections.Generic.List<string>();
        env.Page.MainWorld.AddFunction("log", 1, (_, a) =>
        {
            log.Add(a[0].AsString);
            return JsValue.Undefined;
        });
        env.Task(() => env.Page.Realm.Js.Evaluate(Body, "t.js"));
        Assert.Equal("load listener after micro", string.Join(' ', log));
        Assert.Empty(env.Console.Messages);
    }
}
