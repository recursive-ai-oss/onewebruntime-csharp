using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>Dictionary members read for a script call (Web IDL 3.2.20) are read as a script <c>Get</c>: getters run in order, inherited and proxied members count, and a throw in a getter reaches the caller.</summary>
public sealed class DictionaryMemberReadTests
{
    [Fact]
    public void Members_are_read_in_the_dictionarys_order_through_getters_and_the_prototype_chain()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Script("""
            const order = [];
            const proto = { get composed() { order.push('composed'); return true; } };
            const init = Object.create(proto, {
              bubbles: { get() { order.push('bubbles'); return 1; }, enumerable: true },
              cancelable: { get() { order.push('cancelable'); return ''; }, enumerable: true },
            });
            const e = new Event('x', init);
            log(order.join(',') + ' ' + e.bubbles + ' ' + e.cancelable + ' ' + e.composed);
            const p = new Proxy({}, { get(t, k) { order.push('trap:' + String(k)); return k === 'bubbles'; } });
            log(String(new Event('y', p).bubbles) + ' ' + order.slice(3).join(','));
            """);
        env.Run();
        Assert.Equal(["bubbles,cancelable,composed true false true", "true trap:bubbles,trap:cancelable,trap:composed"], env.Log);
    }

    [Fact]
    public void Plain_data_members_and_getters_mixed_in_one_dictionary_keep_the_read_order()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Script("""
            const order = [];
            const init = { bubbles: true, get cancelable() { order.push('cancelable'); return true; }, composed: true };
            const e = new Event('x', init);
            log(order.join(',') + ' ' + e.bubbles + ' ' + e.cancelable + ' ' + e.composed);
            """);
        env.Run();
        Assert.Equal(["cancelable true true true"], env.Log);
    }

    [Fact]
    public void A_getter_that_throws_reaches_the_script_that_made_the_call_and_nothing_is_made()
    {
        var env = new Env(MutableDocument.Parse("<div id=d></div>"));
        env.Script("""
            try { new Event('x', { get cancelable() { throw new RangeError('boom'); } }); log('no throw'); }
            catch (e) { log(e.constructor.name + ':' + e.message); }
            """);
        env.Run();
        Assert.Equal(["RangeError:boom"], env.Log);
    }
}
