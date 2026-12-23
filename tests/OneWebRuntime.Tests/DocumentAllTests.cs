using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class DocumentAllTests
{
    private static string Run(string script)
    {
        var env = new Env(MutableDocument.Parse("<!doctype html><head><meta name=m></head><body><p id=a></p><a name=n></a><a name=n></a><div name=d></div>"));
        Assert.True(env.Page.RunClassicScript(script, "test.js"), string.Join("; ", System.Linq.Enumerable.Select(env.Console.Messages, m => m.Text)));
        env.RunUntil(() => env.Log.Count > 0);
        return string.Join('|', env.Log);
    }

    // HTML: document.all has an [[IsHTMLDDA]] internal slot.
    [Fact]
    public void Document_all_is_falsy_and_undefined_to_typeof()
        => Assert.Equal("undefined false true false object", Run("log(typeof document.all, !!document.all, document.all == null, document.all === undefined, document.all ? 'x' : typeof Object(document.all.a ? document.body : 0))"));

    [Fact]
    public void Document_all_finds_elements_by_index_id_and_name()
        => Assert.Equal("true A P P 2 P null null true", Run("const all = document.all; log(all.length === document.getElementsByTagName('*').length, all[5] ? all[5].tagName : all.a.tagName, all('a').tagName, all.item('a').tagName, all.n.length, all.namedItem('a').tagName, all.d === undefined ? 'null' : 'd', all(), all === document.all)"));

    // Web IDL 3.7.6/3.7.7: a promise-returning member rejects, whatever is wrong with the call.
    [Fact]
    public void A_promise_member_called_on_the_wrong_object_rejects()
        => Assert.Equal("rejected TypeError", Run("Blob.prototype.text.call({}).catch(e => log('rejected', e.name))"));
}
