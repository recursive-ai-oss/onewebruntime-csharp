using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A listener the platform calls from outside the event loop runs with its document's settings, in the callback and in the microtasks after it.</summary>
public sealed class CallbackSettingsTests
{
    [Fact]
    public void A_relative_fetch_from_a_microtask_after_a_listener_called_from_C_sharp_resolves_against_the_document()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Resolver.Add("https://app.test/data.txt", "hello", "text/plain");
        env.Script("document.getElementById('d').addEventListener('go', () => { Promise.resolve().then(() => fetch('data.txt').then(r => r.text()).then(t => log('got ' + t), e => log('error ' + e.message))); });");
        DomHost host = env.Page.Dom!;
        host.MakeCurrent();
        var d = ((Document)host.Wrap(host.Document.Root)!).GetElementById("d")!;

        // The way a window's own input reaches page script: no loop task is running and no settings are current on this thread.
        d.DispatchEvent(new Event("go"));
        System.Threading.SpinWait.SpinUntil(() => { env.Run(); return env.Log.Count > 0; }, System.TimeSpan.FromSeconds(5));

        Assert.Equal(["got hello"], env.Log);
    }

    [Fact]
    public void A_relative_fetch_made_in_the_listener_itself_resolves_against_the_document_and_this_is_the_current_target()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Resolver.Add("https://app.test/data.txt", "hello", "text/plain");
        env.Script("document.getElementById('d').addEventListener('go', function () { log(String(this === document.getElementById('d'))); fetch('data.txt').then(r => r.text()).then(t => log('got ' + t), e => log('error ' + e.message)); });");
        DomHost host = env.Page.Dom!;
        host.MakeCurrent();
        var d = ((Document)host.Wrap(host.Document.Root)!).GetElementById("d")!;

        d.DispatchEvent(new Event("go"));
        System.Threading.SpinWait.SpinUntil(() => { env.Run(); return env.Log.Count > 1; }, System.TimeSpan.FromSeconds(5));

        Assert.Equal(["true", "got hello"], env.Log);
    }

    [Fact]
    public void A_relative_URL_given_to_Request_in_a_listener_called_from_C_sharp_resolves_against_the_document()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Script("document.getElementById('d').addEventListener('go', () => { try { log(new Request('data.txt').url); } catch (e) { log('error ' + e.message); } });");
        DomHost host = env.Page.Dom!;
        host.MakeCurrent();
        var d = ((Document)host.Wrap(host.Document.Root)!).GetElementById("d")!;

        d.DispatchEvent(new Event("go"));

        Assert.Equal(["https://app.test/data.txt"], env.Log);
    }
}
