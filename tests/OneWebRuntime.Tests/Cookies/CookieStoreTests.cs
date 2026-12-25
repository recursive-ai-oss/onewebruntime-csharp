using System;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Cookies;
using Xunit;
using Rig = RecursiveAI.OneWebRuntime.Tests.TargetNavigationTests.Rig;

namespace RecursiveAI.OneWebRuntime.Tests.Cookies;

/// <summary><c>cookieStore</c> over the host's cookie jar.</summary>
public sealed class CookieStoreTests
{
    private static string Run(Rig r, string body, int frame = -1)
    {
        var window = frame < 0 ? r.Main : r.Main.Children[frame];
        r.Script("window.result = 'pending'; (async () => { " + body + " })().then(v => window.result = String(v), e => window.result = e.name)", window);
        return r.Eval("window.result", window);
    }

    private static Rig Open(string html = "<p>a</p>")
    {
        return new Rig().Start(html);
    }

    private static void Add(Rig r, string setCookie, string url = "https://app.test/") =>
        Assert.True(r.Host.Cookies.SetFromHeader(setCookie, new Uri(url), new CookieContext { TopLevelUrl = new Uri(url) }, r.Host.Clock.UtcNow));

    [Fact]
    public void Set_get_and_delete_share_the_jar_with_document_cookie()
    {
        Rig r = Open();
        Assert.Equal("a=1; b=x=y", Run(r, "await cookieStore.set('a', ' 1 '); await cookieStore.set({ name: 'b', value: 'x=y', sameSite: 'lax' }); return document.cookie"));
        Assert.Equal("{\"name\":\"a\",\"value\":\"1\"}|2|null", Run(r,
            "return JSON.stringify(await cookieStore.get('a')) + '|' + (await cookieStore.getAll()).length + '|' + await cookieStore.get('none')"));
        Assert.Equal("b=x=y", Run(r, "await cookieStore.delete('a'); return document.cookie"));
        Assert.Equal("", Run(r, "await cookieStore.delete({ name: 'b', path: '/' }); return document.cookie"));
        Assert.Equal(0, r.Host.Cookies.Count);
    }

    [Fact]
    public void HttpOnly_cookies_are_neither_read_nor_replaced_nor_announced()
    {
        Rig r = Open();
        Add(r, "secret=1; HttpOnly; Secure; Path=/");
        r.Script("window.log = []; cookieStore.onchange = e => log.push(e)");
        Assert.Equal("0|null", Run(r, "return (await cookieStore.getAll()).length + '|' + await cookieStore.get('secret')"));
        foreach (string call in new[] { "set('secret', 'mine')", "set({ name: 'secret', value: '', expires: 1 })", "delete('secret')", "delete({ name: 'secret' })" })
        {
            Assert.Equal("TypeError", Run(r, "await cookieStore." + call));
        }

        Assert.Equal("1", Assert.Single(r.Host.Cookies.GetAllCookies(r.Host.Clock.UtcNow)).Value);
        Add(r, "secret=2; HttpOnly; Secure; Path=/");
        r.Settle();
        Assert.Equal("0", r.Eval("String(log.length)"));
        Assert.Equal("2", Assert.Single(r.Host.Cookies.GetAllCookies(r.Host.Clock.UtcNow)).Value);
    }

    [Theory]
    [InlineData("set('a;b', '1')")]
    [InlineData("set('a=b', '1')")]
    [InlineData("set('a', '1; Domain=app.test')")]
    [InlineData("set('', 'x=y')")]
    [InlineData("set('', '__Host-x')")]
    [InlineData("set('__Http-a', '1')")]
    [InlineData("set({ name: 'a', value: '1', domain: 'other.test' })")]
    [InlineData("set({ name: 'a', value: '1', domain: '.app.test' })")]
    [InlineData("set({ name: 'a', value: '1', domain: 'test' })")]
    [InlineData("set({ name: 'a', value: '1', path: 'x' })")]
    [InlineData("set({ name: 'a', value: '1', path: '/; HttpOnly' })")]
    [InlineData("set({ name: '__Host-a', value: '1', path: '/x' })")]
    [InlineData("set({ name: 'a', value: '1', expires: 1, maxAge: 1 })")]
    [InlineData("set({ name: 'a', value: 'x'.repeat(4096) })")]
    [InlineData("get()")]
    [InlineData("get({ url: 'https://app.test/other' })")]
    public void What_cannot_be_written_or_asked_is_a_type_error(string call)
    {
        Rig r = Open();
        Assert.Equal("TypeError", Run(r, "await cookieStore." + call));
        Assert.Equal(0, r.Host.Cookies.Count);
    }

    [Fact]
    public void Every_change_to_what_the_document_sees_fires_change()
    {
        Rig r = Open();
        r.Script("window.log = []; cookieStore.addEventListener('change', e => log.push(e.changed.map(c => '+' + c.name + '=' + c.value).join() + e.deleted.map(c => '-' + c.name + (c.value === undefined ? '' : '!')).join()))");
        // A response, another document, script here, and the host.
        Add(r, "server=1; Path=/");
        Add(r, "elsewhere=1; Path=/", "https://other.test/");
        r.Script("document.cookie = 'mine=2'");
        r.Script("cookieStore.set({ name: 'mine', value: '3', expires: 0 })");
        r.Host.Cookies.Clear();
        r.Settle();
        Assert.Equal("+server=1|+mine=2|-mine|-server", r.Eval("log.join('|')"));
    }

    [Fact]
    public void Writing_a_cookie_as_it_is_tells_nothing_and_the_event_lists_stay_the_same_objects()
    {
        Rig r = Open();
        r.Script("window.log = []; cookieStore.onchange = e => log.push(e.changed === e.changed && e.deleted === e.deleted && Object.isFrozen(e.changed))");
        r.Script("document.cookie = 'a=1'; document.cookie = 'a=1'; cookieStore.set('b', '2').then(() => cookieStore.set('b', '2'))");
        Assert.Equal("true,true", r.Eval("String(log)"));
    }

    [Fact]
    public void A_cross_site_frame_reads_and_writes_only_partitioned_cookies()
    {
        var r = new Rig().Page("https://other.test/f", "<p>f</p>").Start("<iframe src=https://other.test/f></iframe>");
        Add(r, "first=1; Secure; SameSite=None; Path=/", "https://other.test/");
        Assert.Equal("0", Run(r, "return (await cookieStore.getAll()).length", frame: 0));
        // As Chrome refuses them: a SameSite cookie, an unpartitioned one, and every delete (which writes a SameSite=Strict cookie).
        foreach (string call in new[] { "set('plain', '1')", "set({ name: 'plain', value: '1', sameSite: 'none' })",
            "set({ name: 'plain', value: '1', partitioned: true })", "delete('first')" })
        {
            Assert.Equal("TypeError", Run(r, "await cookieStore." + call, frame: 0));
        }

        Assert.Equal("p", Run(r, "await cookieStore.set({ name: 'p', value: '1', sameSite: 'none', partitioned: true }); return (await cookieStore.getAll()).map(c => c.name)", frame: 0));
        Assert.Equal("TypeError", Run(r, "await cookieStore.delete({ name: 'p', partitioned: true })", frame: 0));
        Assert.Equal(2, r.Host.Cookies.Count);
    }

    [Fact]
    public void A_srcdoc_frame_stores_nothing_without_an_error()
    {
        Rig r = Open("<iframe srcdoc='<p></p>'></iframe>");
        Assert.Equal("0", Run(r, "await cookieStore.set('a', '1'); await cookieStore.delete('a'); return (await cookieStore.getAll()).length", frame: 0));
    }

    [Fact]
    public void A_sandboxed_frame_has_no_cookies()
    {
        Rig r = Open("<iframe sandbox=allow-scripts srcdoc='<p></p>'></iframe>");
        Assert.Equal("SecurityError", Run(r, "await cookieStore.getAll()", frame: 0));
    }

    [Fact]
    public void A_sandboxed_frame_hears_of_no_cookie_changes()
    {
        var r = new Rig(cookies: new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow }))
            .Page("/f", "<p>f</p>").Start("<iframe sandbox=allow-scripts src=/f></iframe>");
        r.Script("window.log = []; cookieStore.onchange = e => log.push(e.changed[0].name)", r.Main.Children[0]);
        Add(r, "session=1; Secure; SameSite=None; Path=/");
        r.Settle();
        Assert.Equal("0", r.Eval("String(log.length)", r.Main.Children[0]));
    }

    [Fact]
    public void A_cross_site_frame_gets_no_SameSite_cookies_where_third_party_cookies_are_allowed()
    {
        var r = new Rig(cookies: new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow }))
            .Page("https://other.test/f", "<p>f</p>").Start("<iframe src=https://other.test/f></iframe>");
        r.Script("window.log = []; cookieStore.onchange = e => log.push(e.changed.map(c => c.name))", r.Main.Children[0]);
        Add(r, "strict=1; Secure; SameSite=Strict; Path=/", "https://other.test/");
        Add(r, "lax=1; Secure; Path=/", "https://other.test/");
        Add(r, "none=1; Secure; SameSite=None; Path=/", "https://other.test/");
        r.Settle();
        Assert.Equal("none", r.Eval("String(log)", r.Main.Children[0]));
        Assert.Equal("none=1", r.Eval("document.cookie", r.Main.Children[0]));
        r.Script("document.cookie = 'written=1; Secure; SameSite=Strict'; document.cookie = 'unmarked=1'", r.Main.Children[0]);
        Assert.Equal(3, r.Host.Cookies.Count);
    }

    [Fact]
    public void An_expired_HttpOnly_cookie_does_not_refuse_a_write()
    {
        Rig r = Open();
        Add(r, "old=1; HttpOnly; Secure; Path=/; Max-Age=10");
        r.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal("new", Run(r, "await cookieStore.set('old', 'new'); return (await cookieStore.get('old')).value"));
    }

    [Fact]
    public void A_page_over_plain_http_has_no_cookie_store()
    {
        var r = new Rig().Page("http://plain.test/", "<p></p>");
        Task done = r.Main.NavigateAsync(new Uri("http://plain.test/"));
        r.Settle();
        Assert.True(done.IsCompleted);
        Assert.Equal("false,false", r.Eval("String(['cookieStore' in window, 'CookieStore' in window])"));
    }

    [Fact]
    public void A_document_that_is_left_stops_listening()
    {
        Rig r = Open();
        r.Page("/b", "<p>b</p>");
        r.Script("cookieStore.onchange = () => 1; location.href = '/b'");
        Add(r, "later=1; Path=/");
        r.Settle();
        Assert.Equal("later", Run(r, "return (await cookieStore.get('later')).name"));
    }
}
