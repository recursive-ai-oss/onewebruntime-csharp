using System;
using System.Collections.Generic;
using System.IO;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;
using HtmlStorage = RecursiveAI.OneWebRuntime.Html.Storage;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

public class WebStorageTests
{
    private const string Origin = "https://a.test";

    private static WebStorageArea Local(IStorageResolver r) =>
        WebStorageRegistry.For(r).Get(StorageKind.LocalStorage, Origin, "");

    [Fact]
    public void Items_keep_insertion_order_and_report_length_and_keys()
    {
        var a = new WebStorageArea(null);
        a.Set("b", "1", "u", null);
        a.Set("a", "2", "u", null);
        a.Set("b", "3", "u", null);
        Assert.Equal(2, a.Count);
        Assert.Equal("b", a.KeyAt(0));
        Assert.Equal("a", a.KeyAt(1));
        Assert.Null(a.KeyAt(2));
        Assert.Equal("3", a.Get("b"));
        Assert.Null(a.Get("zzz"));
        a.Remove("b", "u", null);
        a.Clear("u", null);
        Assert.Equal(0, a.Count);
        Assert.Equal(0, a.UsedUnits);
    }

    [Fact]
    public void Quota_is_five_mebi_code_units_for_keys_and_values_and_a_failed_set_changes_nothing()
    {
        var a = new WebStorageArea(null);
        string big = new('x', (int)(WebStorageArea.QuotaUnits - 1) - 1);
        a.Set("k", big, "u", null);   // 1 + (quota - 2) units
        Assert.Equal(WebStorageArea.QuotaUnits - 1, a.UsedUnits);
        var e = Assert.Throws<DomError>(() => a.Set("kk", "vv", "u", null));
        Assert.Equal("QuotaExceededError", e.Name);
        Assert.Equal(WebStorageArea.QuotaUnits - 1, a.UsedUnits);
        Assert.Null(a.Get("kk"));
        // One more unit fits exactly; replacing with the same size is fine; growing past the limit is not.
        a.Set("k", big + "y", "u", null);
        Assert.Equal(WebStorageArea.QuotaUnits, a.UsedUnits);
        Assert.Equal("QuotaExceededError", Assert.Throws<DomError>(() => a.Set("k", big + "yy", "u", null)).Name);
        Assert.Equal("QuotaExceededError", Assert.Throws<DomError>(() => a.Set("q", "", "u", null)).Name);
        a.Remove("k", "u", null);
        a.Set("k", "small", "u", null);
    }

    [Fact]
    public void Setting_an_equal_value_does_nothing_and_sends_no_event()
    {
        var loop = new StubLoop();
        var a = new WebStorageArea(null);
        var a1 = new object();
        var a2 = new object();
        var got = new List<StorageChange>();
        a.Subscribe(a2, loop, got.Add);
        a.Set("k", "v", "u", a1);
        a.Set("k", "v", "u", a1);
        loop.RunUntilIdle();
        Assert.Single(got);
    }

    [Fact]
    public void Changes_reach_every_other_watcher_as_a_task_but_not_the_source()
    {
        var loop = new StubLoop();
        var area = new WebStorageArea(null);
        var src = new object();
        var other1 = new object();
        var other2 = new object();
        var seenBySource = new List<StorageChange>();
        var seen1 = new List<StorageChange>();
        var seen2 = new List<StorageChange>();
        area.Subscribe(src, loop, seenBySource.Add);
        area.Subscribe(other1, loop, seen1.Add);
        var sub2 = area.Subscribe(other2, loop, seen2.Add);

        area.Set("k", "1", "https://a.test/p", src);
        Assert.Empty(seen1);        // queued, not run yet: the event is a task of the DOM manipulation source
        loop.RunUntilIdle();
        area.Set("k", "2", "https://a.test/p", src);
        area.Remove("k", "https://a.test/p", src);
        area.Set("a", "x", "https://a.test/p", src);
        sub2.Dispose();
        area.Clear("https://a.test/p", src);
        area.Clear("https://a.test/p", src);   // already empty: no event
        loop.RunUntilIdle();

        Assert.Empty(seenBySource);
        Assert.Equal(
            [("k", null, "1"), ("k", "1", "2"), ("k", "2", null), ("a", null, "x"), (null, null, null)],
            seen1.ConvertAll(c => (c.Key, c.OldValue, c.NewValue)));
        Assert.Equal(4, seen2.Count);   // the four changes made before it was disposed; the clear came after
        Assert.Equal("https://a.test/p", seen1[0].Url);
    }

    [Fact]
    public void Storage_objects_of_one_key_share_the_area_and_notify_each_other()
    {
        var resolver = new InMemoryStorageResolver();
        var loop = new StubLoop();
        var received = new List<(string? Key, string? Old, string? New, string Url, HtmlStorage Target)>();
        var s1 = new HtmlStorage(Local(resolver), "https://a.test/one", loop, (c, s) => received.Add((c.Key, c.OldValue, c.NewValue, c.Url, s)));
        var s2 = new HtmlStorage(Local(resolver), "https://a.test/two", loop, (c, s) => received.Add((c.Key, c.OldValue, c.NewValue, c.Url, s)));
        s1.SetItem("color", "red");
        Assert.Equal("red", s2.GetItem("color"));
        Assert.Equal(1u, s2.Length);
        loop.RunUntilIdle();
        Assert.Equal([("color", (string?)null, (string?)"red", "https://a.test/one", s2)], received);
        s2.RemoveItem("color");
        s2.RemoveItem("color");
        s1["n"] = "1";
        Assert.Equal("1", s2["n"]);
        Assert.Equal(["n"], s2.SupportedPropertyNames);
        s1.Detach();
        s2.Clear();
        loop.RunUntilIdle();
        Assert.Equal(3, received.Count);   // remove (to s1), n set (to s2), and nothing to the detached s1
    }

    [Fact]
    public void Storage_survives_a_restart_including_lone_surrogates()
    {
        string dir = Path.Combine(Path.GetTempPath(), "owr-ws-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var first = Local(new DirectoryStorageResolver(dir));
            first.Set("a", "1", "u", null);
            first.Set("lone\uD800", "v\uDC00x", "u", null);
            first.Set("gone", "x", "u", null);
            first.Remove("gone", "u", null);
            var second = Local(new DirectoryStorageResolver(dir));
            Assert.Equal(["a", "lone\uD800"], second.Keys());
            Assert.Equal("v\uDC00x", second.Get("lone\uD800"));
            Assert.Equal("1", second.Get("a"));
            Assert.Equal(10, second.UsedUnits);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Writes_are_flushed_once_in_a_task_when_a_loop_is_given()
    {
        var resolver = new InMemoryStorageResolver();
        var loop = new StubLoop();
        var a = Local(resolver);
        var writer = new object();
        using IDisposable watching = a.Subscribe(writer, loop, _ => { });
        a.Set("a", "1", "u", writer);
        a.Set("b", "2", "u", writer);
        Assert.Equal(1, loop.QueuedTasks);
        Assert.Equal(0, WebStorageRegistryProbe(resolver));   // nothing written yet
        loop.RunUntilIdle();
        Assert.True(WebStorageRegistryProbe(resolver) > 0);
    }

    private static int WebStorageRegistryProbe(InMemoryStorageResolver resolver)
    {
        var area = resolver.Resolve(new StorageLocation(StorageKind.LocalStorage, Origin));
        try
        {
            using var s = area.OpenAsync("webstorage-v1", StorageMode.Read, default).AsTask().GetAwaiter().GetResult();
            return (int)s.Length;
        }
        catch (FileNotFoundException)
        {
            return 0;
        }
    }

    [Fact]
    public void A_corrupt_blob_is_ignored_and_replaced()
    {
        var resolver = new InMemoryStorageResolver();
        var area = resolver.Resolve(new StorageLocation(StorageKind.LocalStorage, Origin));
        using (var s = StorageWait.Run(area.OpenAsync("webstorage-v1", StorageMode.Write, default)))
        {
            s.Write([0x4F, 0x57, 0x53, 0x31, 0xFF, 0xFF, 0xFF, 0x7F]);   // right magic, absurd count
        }
        var a = Local(resolver);
        Assert.Equal(0, a.Count);
        a.Set("k", "v", "u", null);
        Assert.Equal("v", Local(new Wrapped(resolver)).Get("k"));
    }

    private sealed class Wrapped(IStorageResolver inner) : IStorageResolver
    {
        public IStorageArea Resolve(StorageLocation location) => inner.Resolve(location);
    }

    [Fact]
    public void Opaque_origins_and_refusing_hosts_give_SecurityError()
    {
        var resolver = new InMemoryStorageResolver();
        var reg = WebStorageRegistry.For(resolver);
        Assert.Equal("SecurityError", Assert.Throws<DomError>(() => reg.Get(StorageKind.LocalStorage, "null", "")).Name);
        Assert.Equal("SecurityError", Assert.Throws<DomError>(() => WebStorageRegistry.For(new Refusing()).Get(StorageKind.SessionStorage, Origin, "s1")).Name);
    }

    private sealed class Refusing : IStorageResolver
    {
        public IStorageArea Resolve(StorageLocation location) => throw new InvalidOperationException("no storage");
    }

    [Fact]
    public void Local_and_session_storage_and_sessions_are_separate()
    {
        var reg = WebStorageRegistry.For(new InMemoryStorageResolver());
        var local = reg.Get(StorageKind.LocalStorage, Origin, "");
        var s1 = reg.Get(StorageKind.SessionStorage, Origin, "tab1");
        var s2 = reg.Get(StorageKind.SessionStorage, Origin, "tab2");
        local.Set("k", "local", "u", null);
        s1.Set("k", "one", "u", null);
        Assert.Equal("local", local.Get("k"));
        Assert.Equal("one", s1.Get("k"));
        Assert.Null(s2.Get("k"));
        Assert.Same(s1, reg.Get(StorageKind.SessionStorage, Origin, "tab1"));
    }
}
