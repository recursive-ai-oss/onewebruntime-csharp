using System;
using System.Linq;
using RecursiveAI.OneWebRuntime.Cookies;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Cookies;

// The cookie store against RFC 6265bis (storage and retrieval models), CHIPS partitioning and the third-party default of current browsers.
public sealed class CookieJarTests
{
    private static readonly DateTimeOffset s_now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly Uri s_app = new("https://www.app.test/dir/page");

    // A request made by the top-level document (first party).
    private static CookieContext First(Uri? top = null) => new() { TopLevelUrl = top ?? s_app };

    private static bool Set(CookieJar jar, string setCookie, Uri? url = null, CookieContext? ctx = null, DateTimeOffset? now = null) =>
        jar.SetFromHeader(setCookie, url ?? s_app, ctx ?? First(url), now ?? s_now);

    // The header with its pairs sorted, for cookies whose order is not what the test is about.
    private static string Sorted(string header) => string.Join("; ", header.Split("; ", StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));

    private static string Header(CookieJar jar, Uri? url = null, CookieContext? ctx = null, DateTimeOffset? now = null) =>
        jar.GetCookieHeader(url ?? s_app, ctx ?? First(url), now ?? s_now);

    // ---- parsing ----

    [Theory]
    [InlineData("a=b", "a=b")]
    [InlineData("  a  =  b  ; Path=/", "a=b")]
    [InlineData("a=b=c", "a=b=c")]
    [InlineData("a=", "a=")]
    [InlineData("novalue", "novalue")]
    [InlineData("=nameless", "nameless")]
    [InlineData("a=\"quoted\"", "a=\"quoted\"")]
    [InlineData("a=b\tc", "a=b\tc")]
    public void Name_value_pairs_follow_the_set_cookie_grammar(string setCookie, string expected)
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, setCookie));
        Assert.Equal(expected, Header(jar));
    }

    [Theory]
    [InlineData("")]
    [InlineData(";Path=/")]
    [InlineData("=")]
    [InlineData("a=b\u0001")]
    [InlineData("a=b\nc")]
    [InlineData("a=b\u007f")]
    [InlineData("=__Host-x")]
    [InlineData("__Secure-x")]
    public void Unacceptable_strings_are_ignored_whole(string setCookie)
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, setCookie));
        Assert.Equal(0, jar.Count);
    }

    [Fact]
    public void Name_plus_value_is_limited_to_4096_bytes_and_attribute_values_to_1024()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, new string('n', 4000) + "=" + new string('v', 96)));
        Assert.False(Set(jar, new string('n', 4000) + "=" + new string('v', 97)));
        Assert.True(Set(jar, "p=1; Path=/" + new string('x', 2000)));
        // An attribute value over 1024 bytes is dropped, so the path is the default one.
        Assert.Equal("/dir", jar.GetAllCookies(s_now).Single(c => c.Name == "p").Path);
    }

    [Fact]
    public void Max_age_wins_over_expires_and_a_non_positive_value_deletes()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Expires=Wed, 01 Jan 2020 00:00:00 GMT; Max-Age=60"));
        Assert.Equal(s_now.AddSeconds(60), jar.GetAllCookies(s_now).Single().Expires);
        Assert.True(Set(jar, "a=2; Max-Age=0"));
        Assert.Equal(0, jar.Count);
        Assert.False(Set(jar, "a=3; Max-Age=-5"));
        Assert.True(Set(jar, "a=4; Max-Age=abc"));
        Assert.Null(jar.GetAllCookies(s_now).Single().Expires);
    }

    [Theory]
    [InlineData("Wed, 09 Jun 2027 10:18:14 GMT", 2027, 6, 9, 10, 18, 14)]
    [InlineData("Wednesday, 09-Jun-27 10:18:14 GMT", 2027, 6, 9, 10, 18, 14)]
    [InlineData("Wed Jun  9 10:18:14 2027", 2027, 6, 9, 10, 18, 14)]
    [InlineData("9 jun 27 1:2:3", 2027, 6, 9, 1, 2, 3)]
    [InlineData("Thu, 01 Jan 70 00:00:00 GMT", 1970, 1, 1, 0, 0, 0)]
    public void Expires_uses_the_tolerant_cookie_date_algorithm(string text, int y, int mo, int d, int h, int mi, int s)
    {
        Assert.True(CookieDate.TryParse(text, out DateTimeOffset date));
        Assert.Equal(new DateTimeOffset(y, mo, d, h, mi, s, TimeSpan.Zero), date);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Wed, 32 Jun 2027 10:18:14 GMT")]
    [InlineData("Wed, 09 Jun 1600 10:18:14 GMT")]
    [InlineData("Wed, 09 Jun 2027 24:18:14 GMT")]
    [InlineData("Wed, 09 Jun 2027")]
    [InlineData("Wed, 31 Feb 2027 10:18:14 GMT")]
    public void A_date_that_does_not_parse_is_ignored(string text) => Assert.False(CookieDate.TryParse(text, out _));

    [Fact]
    public void A_lifetime_is_capped_at_400_days()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Max-Age=999999999"));
        Assert.True(Set(jar, "b=1; Expires=Fri, 01 Jan 2100 00:00:00 GMT"));
        Assert.All(jar.GetAllCookies(s_now), c => Assert.Equal(s_now.AddDays(400), c.Expires));
    }

    [Fact]
    public void A_cookie_that_has_expired_by_now_is_not_sent_and_is_dropped()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Max-Age=10"));
        Assert.Equal("a=1", Header(jar, now: s_now.AddSeconds(9)));
        Assert.Equal("", Header(jar, now: s_now.AddSeconds(10)));
        Assert.Equal(0, jar.Count);
    }

    // ---- domain, path, public suffix ----

    [Fact]
    public void A_host_only_cookie_goes_to_that_host_and_a_domain_cookie_to_its_subdomains()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "h=1; Path=/"));
        Assert.True(Set(jar, "d=1; Domain=.App.Test; Path=/"));
        Assert.Equal("d=1; h=1", Sorted(Header(jar, new Uri("https://www.app.test/"))));
        Assert.Equal("d=1", Header(jar, new Uri("https://deep.www.app.test/")));
        Assert.Equal("d=1", Header(jar, new Uri("https://app.test/")));
        Assert.Equal("", Header(jar, new Uri("https://notapp.test/")));
    }

    [Theory]
    [InlineData("a=1; Domain=other.test")]
    [InlineData("a=1; Domain=test")]
    [InlineData("a=1; Domain=com")]
    [InlineData("a=1; Domain=sub.www.app.test")]
    public void A_domain_that_the_host_does_not_match_or_that_is_a_public_suffix_is_refused(string setCookie)
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, setCookie));
        Assert.False(Set(jar, "a=1; Domain=co.uk", new Uri("https://shop.example.co.uk/")));
        Assert.Equal(0, jar.Count);
    }

    [Fact]
    public void A_domain_equal_to_a_public_suffix_host_makes_a_host_only_cookie()
    {
        var jar = new CookieJar();
        var url = new Uri("https://example.github.io/");
        Assert.True(Set(jar, "a=1; Domain=github.io", new Uri("https://github.io/")));
        Assert.True(jar.GetAllCookies(s_now).Single().HostOnly);
        Assert.False(Set(jar, "b=1; Domain=github.io", url));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/page", "/")]
    [InlineData("/a/b/c", "/a/b")]
    [InlineData("/a/b/", "/a/b")]
    public void The_default_path_is_the_directory_of_the_request_path(string path, string expected) =>
        Assert.Equal(expected, CookieJar.DefaultPath(new Uri("https://x.test" + path)));

    [Fact]
    public void Paths_match_on_a_segment_boundary_and_longer_paths_come_first()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "root=1; Path=/"));
        Assert.True(Set(jar, "dir=1; Path=/dir"));
        Assert.True(Set(jar, "deep=1; Path=/dir/deep"));
        Assert.True(Set(jar, "slash=1; Path=/dir/"));
        Assert.Equal("deep=1; slash=1; dir=1; root=1", Header(jar, new Uri("https://www.app.test/dir/deep/x")));
        Assert.Equal("root=1", Header(jar, new Uri("https://www.app.test/directory")));
        Assert.Equal("dir=1; root=1", Header(jar, new Uri("https://www.app.test/dir")));
    }

    [Fact]
    public void Cookies_of_equal_path_length_are_ordered_by_creation_time_and_a_replacement_keeps_its_place()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1", now: s_now));
        Assert.True(Set(jar, "b=1", now: s_now.AddSeconds(1)));
        Assert.True(Set(jar, "a=2", now: s_now.AddSeconds(2)));
        Assert.Equal("a=2; b=1", Header(jar, now: s_now.AddSeconds(3)));
    }

    [Fact]
    public void A_cookie_is_identified_by_name_domain_path_and_partition()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Path=/x"));
        Assert.True(Set(jar, "a=2; Path=/y"));
        Assert.True(Set(jar, "a=3; Path=/x; Domain=app.test"));
        Assert.Equal(3, jar.Count);
        Assert.True(Set(jar, "a=4; Path=/x"));
        Assert.Equal(3, jar.Count);
    }

    // ---- secure, prefixes, HttpOnly ----

    [Fact]
    public void Secure_cookies_need_a_secure_scheme_but_loopback_counts_as_secure()
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, "a=1; Secure", new Uri("http://www.app.test/")));
        Assert.True(Set(jar, "a=1; Secure"));
        Assert.Equal("", Header(jar, new Uri("http://www.app.test/")));
        Assert.Equal("a=1", Header(jar));
        Assert.True(Set(jar, "l=1; Secure", new Uri("http://localhost:8080/")));
        Assert.Equal("l=1", Header(jar, new Uri("http://localhost:8080/")));
    }

    [Fact]
    public void Prefixes_are_checked_case_insensitively()
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, "__Secure-a=1"));
        Assert.False(Set(jar, "__secure-a=1; Secure", new Uri("http://www.app.test/")));
        Assert.True(Set(jar, "__SECURE-a=1; Secure; Path=/"));
        Assert.False(Set(jar, "__Host-a=1; Secure; Domain=app.test"));
        Assert.False(Set(jar, "__Host-a=1; Secure; Path=/dir"));
        Assert.False(Set(jar, "__Host-a=1; Path=/"));
        Assert.True(Set(jar, "__hOsT-a=1; Secure; Path=/"));
        Assert.Equal(Sorted("__SECURE-a=1; __hOsT-a=1"), Sorted(Header(jar, new Uri("https://www.app.test/"))));
    }

    [Fact]
    public void An_insecure_origin_cannot_shadow_or_overwrite_a_secure_cookie()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=secure; Secure; Domain=app.test"));
        Assert.False(Set(jar, "a=plain", new Uri("http://www.app.test/")));
        Assert.True(Set(jar, "other=plain", new Uri("http://www.app.test/")));
        Assert.Equal("a=secure; other=plain", Header(jar));
    }

    [Fact]
    public void HttpOnly_is_hidden_from_and_cannot_be_set_or_replaced_through_the_document()
    {
        var jar = new CookieJar();
        var script = new CookieContext { TopLevelUrl = s_app, IsHttpApi = false };
        Assert.True(Set(jar, "h=1; HttpOnly"));
        Assert.True(Set(jar, "v=1"));
        Assert.Equal("h=1; v=1", Sorted(Header(jar)));
        Assert.Equal("v=1", Header(jar, ctx: script));
        Assert.False(Set(jar, "x=1; HttpOnly", ctx: script));
        Assert.False(Set(jar, "h=2", ctx: script));
        Assert.Equal("h=1; v=1", Sorted(Header(jar)));
    }

    // ---- SameSite ----

    private static readonly Uri s_other = new("https://api.other.test/data");

    private static CookieContext Cross(bool nav = false, bool safe = true) =>
        new() { TopLevelUrl = s_app, IsTopLevelNavigation = nav, IsSafeMethod = safe };

    [Fact]
    public void Lax_is_the_default_and_is_sent_on_same_site_requests_and_safe_top_level_navigations_only()
    {
        var jar = new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow });
        Assert.True(Set(jar, "u=1", s_other, new CookieContext { TopLevelUrl = s_other }));
        Assert.True(Set(jar, "l=1; SameSite=Lax", s_other, new CookieContext { TopLevelUrl = s_other }));
        Assert.True(Set(jar, "s=1; SameSite=Strict", s_other, new CookieContext { TopLevelUrl = s_other }));
        Assert.True(Set(jar, "n=1; SameSite=None; Secure", s_other, new CookieContext { TopLevelUrl = s_other }));
        Assert.Equal("l=1; n=1; s=1; u=1", Sorted(Header(jar, s_other, new CookieContext { TopLevelUrl = s_other })));
        Assert.Equal("n=1", Header(jar, s_other, Cross()));
        // A top-level navigation to that site from another one: Lax cookies go along with a safe method.
        var nav = new CookieContext { TopLevelUrl = s_app, IsTopLevelNavigation = true };
        Assert.Equal("l=1; n=1; u=1", Sorted(Header(jar, s_other, nav)));
        Assert.Equal("n=1", Header(jar, s_other, new CookieContext { TopLevelUrl = s_app, IsTopLevelNavigation = true, IsSafeMethod = false }));
    }

    [Fact]
    public void A_request_started_by_another_site_inside_the_page_is_cross_site_even_to_the_pages_own_site()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "s=1; SameSite=Strict"));
        Assert.Equal("s=1", Header(jar));
        var framed = new CookieContext { TopLevelUrl = s_app, InitiatorUrl = s_other };
        Assert.Equal("", Header(jar, ctx: framed));
    }

    [Fact]
    public void SameSite_cookies_from_a_cross_site_response_are_refused_except_after_a_top_level_navigation()
    {
        var jar = new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow });
        Assert.False(Set(jar, "a=1", s_other, Cross()));
        Assert.False(Set(jar, "a=1; SameSite=Strict", s_other, Cross()));
        Assert.True(Set(jar, "a=1; SameSite=None; Secure", s_other, Cross()));
        Assert.True(Set(jar, "b=1", s_other, new CookieContext { TopLevelUrl = s_app, IsTopLevelNavigation = true }));
    }

    [Fact]
    public void SameSite_None_and_Partitioned_require_Secure()
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, "a=1; SameSite=None"));
        Assert.False(Set(jar, "a=1; Partitioned"));
        Assert.True(Set(jar, "a=1; SameSite=None; Secure"));
    }

    // ---- third parties and partitioning ----

    [Fact]
    public void Unpartitioned_cookies_are_blocked_in_a_cross_site_context_by_default()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "fp=1; SameSite=None; Secure", s_other, new CookieContext { TopLevelUrl = s_other }));
        Assert.False(Set(jar, "tp=1; SameSite=None; Secure", s_other, Cross()));
        Assert.Equal("", Header(jar, s_other, Cross()));
        Assert.Equal("fp=1", Header(jar, s_other, new CookieContext { TopLevelUrl = s_other }));
    }

    [Fact]
    public void Partitioned_cookies_are_keyed_by_the_top_level_site_and_work_in_a_cross_site_context()
    {
        var jar = new CookieJar();
        var underApp = Cross();
        var underOther = new CookieContext { TopLevelUrl = new Uri("https://third.test/") };
        Assert.True(Set(jar, "p=app; SameSite=None; Secure; Partitioned", s_other, underApp));
        Assert.True(Set(jar, "p=third; SameSite=None; Secure; Partitioned", s_other, underOther));
        Assert.Equal(2, jar.Count);
        Assert.Equal("p=app", Header(jar, s_other, underApp));
        Assert.Equal("p=third", Header(jar, s_other, underOther));
        Assert.Equal("", Header(jar, s_other, new CookieContext { TopLevelUrl = new Uri("https://elsewhere.test/") }));
        Assert.Equal("https://app.test", jar.GetAllCookies(s_now).Single(c => c.Value == "app").PartitionKey);
        // The same site's subdomains share a partition (the key is the site, not the host).
        Assert.Equal("p=app", Header(jar, s_other, new CookieContext { TopLevelUrl = new Uri("https://login.app.test/") }));
    }

    [Fact]
    public void The_allow_policy_lets_unpartitioned_cookies_follow_SameSite_alone()
    {
        var jar = new CookieJar(new CookieJarOptions { ThirdParty = ThirdPartyCookiePolicy.Allow });
        Assert.True(Set(jar, "tp=1; SameSite=None; Secure", s_other, Cross()));
        Assert.Equal("tp=1", Header(jar, s_other, Cross()));
    }

    // ---- limits ----

    [Fact]
    public void Per_domain_eviction_drops_expired_cookies_first_and_then_the_least_recently_used()
    {
        var jar = new CookieJar(new CookieJarOptions { MaxCookiesPerDomain = 3 });
        string[] Names(DateTimeOffset at) => jar.GetAllCookies(at).Select(c => c.Name).Order().ToArray();
        Assert.True(Set(jar, "a=1; Path=/", now: s_now));
        Assert.True(Set(jar, "b=1; Path=/b", now: s_now.AddSeconds(1)));
        Assert.True(Set(jar, "c=1; Path=/c; Max-Age=5", now: s_now.AddSeconds(2)));
        // Reading the page's cookies uses a only (b and c are for other paths), so b is the least recently used.
        Assert.Equal("a=1", Header(jar, now: s_now.AddSeconds(3)));
        Assert.True(Set(jar, "d=1; Path=/d", now: s_now.AddSeconds(4)));
        Assert.Equal(new[] { "a", "c", "d" }, Names(s_now.AddSeconds(4)));
        // c has expired by now, so it goes before anything else is evicted.
        Assert.True(Set(jar, "e=1; Path=/e", now: s_now.AddSeconds(10)));
        Assert.Equal(new[] { "a", "d", "e" }, Names(s_now.AddSeconds(10)));
    }

    [Fact]
    public void The_total_limit_evicts_the_least_recently_used_cookie_of_any_domain()
    {
        var jar = new CookieJar(new CookieJarOptions { MaxCookies = 3 });
        for (int i = 0; i < 5; i++)
        {
            Assert.True(Set(jar, "k=" + i, new Uri("https://h" + i + ".test/"), now: s_now.AddSeconds(i)));
        }

        Assert.Equal(3, jar.Count);
        Assert.Equal(new[] { "h2.test", "h3.test", "h4.test" }, jar.GetAllCookies(s_now.AddSeconds(5)).Select(c => c.Domain).Order().ToArray());
    }

    [Fact]
    public void A_disabled_jar_stores_and_sends_nothing()
    {
        var jar = new CookieJar { Enabled = false };
        Assert.False(Set(jar, "a=1"));
        jar.Enabled = true;
        Assert.True(Set(jar, "a=1"));
        jar.Enabled = false;
        Assert.Equal("", Header(jar));
    }

    [Fact]
    public void Only_http_family_URLs_have_cookies()
    {
        var jar = new CookieJar();
        Assert.False(Set(jar, "a=1", new Uri("file:///tmp/x")));
        Assert.False(Set(jar, "a=1", new Uri("data:text/plain,hi")));
        Assert.Equal("", Header(jar, new Uri("ftp://x.test/")));
    }

    // ---- the C# API ----

    [Fact]
    public void The_host_can_seed_read_remove_and_clear_cookies()
    {
        var jar = new CookieJar();
        int changes = 0;
        jar.Changed += (_, _) => changes++;
        jar.Add(new Cookie("session", "abc", "www.app.test") { HttpOnly = true, Secure = true }, s_now);
        jar.Add(new Cookie("pref", "dark", "app.test") { HostOnly = false }, s_now);
        Assert.Equal("pref=dark; session=abc", Sorted(Header(jar)));
        Assert.Equal(2, jar.GetAllCookies(s_now).Count);
        Assert.True(jar.Remove("session", "www.app.test"));
        Assert.False(jar.Remove("session", "www.app.test"));
        Assert.Equal(1, jar.ClearDomain("app.test"));
        jar.Add(new Cookie("x", "1", "app.test"), s_now);
        Assert.Equal(1, jar.Clear());
        Assert.Equal(0, jar.Count);
        Assert.True(changes >= 5);
        jar.Add(new Cookie("old", "1", "app.test") { Expires = s_now.AddSeconds(-1) }, s_now);
        Assert.Equal(0, jar.Count);
    }

    [Fact]
    public void Export_and_import_round_trip_and_hostile_input_is_bounded()
    {
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Max-Age=3600; Path=/dir; HttpOnly"));
        Assert.True(Set(jar, "p=2; Secure; SameSite=None; Partitioned", s_other, Cross()));
        byte[] data = CookiePersistence.Export(jar, s_now);
        var copy = new CookieJar();
        Assert.Equal(2, CookiePersistence.Import(copy, data, s_now));
        Assert.Equal(jar.GetAllCookies(s_now).OrderBy(c => c.Name).Select(Describe), copy.GetAllCookies(s_now).OrderBy(c => c.Name).Select(Describe));
        // The cookie that had an hour to live is gone two days later; the session cookie stays.
        Assert.Equal(1, CookiePersistence.Import(new CookieJar(), data, s_now.AddDays(2)));
        Assert.Throws<FormatException>(() => CookiePersistence.Import(copy, "{\"cookies\":"u8, s_now));
        Assert.Throws<FormatException>(() => CookiePersistence.Import(copy, "[]"u8, s_now));
        Assert.Equal(0, CookiePersistence.Import(copy, "{\"cookies\":[1,{\"name\":\"x\"},{\"name\":\"n\",\"value\":\"v\",\"domain\":\"d.test\",\"path\":\"nope\"}]}"u8, s_now));
        Assert.Throws<FormatException>(() => CookiePersistence.Import(copy, new byte[17 * 1024 * 1024], s_now));
        string deep = new string('[', 100) + new string(']', 100);
        Assert.Throws<FormatException>(() => CookiePersistence.Import(copy, System.Text.Encoding.UTF8.GetBytes("{\"cookies\":" + deep + "}"), s_now));
    }

    private static string Describe(Cookie c) =>
        string.Join('|', c.Name, c.Value, c.Domain, c.HostOnly, c.Path, c.Expires?.ToUnixTimeSeconds(), c.Secure, c.HttpOnly, c.SameSite, c.PartitionKey);

    [Fact]
    public async System.Threading.Tasks.Task A_jar_persists_through_the_storage_seam()
    {
        var storage = new RecursiveAI.OneWebRuntime.Host.InMemoryStorageResolver();
        var jar = new CookieJar();
        Assert.True(Set(jar, "a=1; Max-Age=3600"));
        await CookiePersistence.SaveAsync(jar, storage, s_now);
        var fresh = new CookieJar();
        Assert.Equal(0, await CookiePersistence.LoadAsync(fresh, new RecursiveAI.OneWebRuntime.Host.InMemoryStorageResolver(), s_now));
        Assert.Equal(1, await CookiePersistence.LoadAsync(fresh, storage, s_now));
        Assert.Equal("a=1", Header(fresh));
    }

    // ---- the public suffix list ----

    [Theory]
    [InlineData("com", true)]
    [InlineData("co.uk", true)]
    [InlineData("uk", true)]
    [InlineData("github.io", true)]
    [InlineData("example.com", false)]
    [InlineData("www.example.co.uk", false)]
    [InlineData("foo.ck", true)]
    [InlineData("www.ck", false)]
    [InlineData("notatld", true)]
    [InlineData("xn--fiqs8s", true)]
    [InlineData("", false)]
    public void Public_suffixes_follow_the_list_with_wildcards_and_exceptions(string host, bool expected) =>
        Assert.Equal(expected, PublicSuffixList.IsPublicSuffix(host));

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("example.com", "example.com")]
    [InlineData("a.b.example.co.uk", "example.co.uk")]
    [InlineData("user.github.io", "user.github.io")]
    [InlineData("a.user.github.io", "user.github.io")]
    [InlineData("a.b.ck", "a.b.ck")]
    [InlineData("www.ck", "www.ck")]
    [InlineData("x.www.ck", "www.ck")]
    [InlineData("app.test", "app.test")]
    public void Registrable_domains_are_one_label_above_the_suffix(string host, string expected) =>
        Assert.Equal(expected, PublicSuffixList.GetRegistrableDomain(host));

    [Theory]
    [InlineData("com")]
    [InlineData("co.uk")]
    [InlineData("foo.ck")]
    public void A_public_suffix_has_no_registrable_domain(string host) => Assert.Null(PublicSuffixList.GetRegistrableDomain(host));

    [Theory]
    [InlineData("https://www.example.co.uk/x", "https://example.co.uk")]
    [InlineData("http://example.co.uk/", "http://example.co.uk")]
    [InlineData("https://192.168.1.2:8080/", "https://192.168.1.2")]
    [InlineData("https://[::1]/", "https://::1")]
    [InlineData("https://co.uk/", "https://co.uk")]
    [InlineData("https://localhost/", "https://localhost")]
    public void A_site_is_the_scheme_and_the_registrable_domain(string url, string expected) =>
        Assert.Equal(expected, CookieJar.SiteOf(new Uri(url)));
}
