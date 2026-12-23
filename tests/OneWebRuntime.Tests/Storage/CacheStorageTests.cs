using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Fetch;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary><c>caches</c> (Service Workers, the Cache API) driven from C#, over the host's storage.</summary>
public sealed class CacheStorageTests
{
    private const string Url = "https://app.test/data";

    private sealed class Page
    {
        private readonly ManualSynchronizationContext _sync = new();

        public Page(IStorageResolver storage, string url = "https://app.test/index.html")
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var host = new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync, Storage = storage };
            Window = new ScriptingContext(host, new Uri(url)).WindowObject;
            Context = Window.Scripting;
        }

        public ScriptingContext Context { get; }

        public Window Window { get; }

        // Runs the steps as a loop task and turns the loop until their promise settles; storage may answer from another thread.
        public T Wait<T>(Func<Task<T>> steps)
        {
            Task<T>? task = null;
            Context.Loop.QueueTask(TaskSource.Miscellaneous, () => task = steps());
            Assert.True(SpinWait.SpinUntil(() =>
            {
                _sync.RunUntilEmpty();
                return task is { IsCompleted: true };
            }, TimeSpan.FromSeconds(30)));
            return task!.GetAwaiter().GetResult();
        }

        public void Wait(Func<Task> steps) => Wait(() => Finish(steps()));

        private static async Task<bool> Finish(Task task)
        {
            await task;
            return true;
        }
    }

    private static Response Answer(string body) => new(body, new ResponseInit { Status = 201 });

    private static void WithDirectory(Action<string> test)
    {
        string root = Directory.CreateTempSubdirectory("caches").FullName;
        try
        {
            test(root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void What_is_put_is_kept_in_the_hosts_storage() => WithDirectory(root =>
    {
        var first = new Page(new DirectoryStorageResolver(root));
        var cache = first.Wait(() => first.Window.Caches.Open("v1"));
        first.Wait(() => cache.Put(Url, Answer("kept")));

        // Another resolver over the same directory stands for the program started again.
        var second = new Page(new DirectoryStorageResolver(root));
        Assert.Equal(["v1"], second.Wait(() => second.Window.Caches.Keys()));
        Response found = second.Wait(() => second.Window.Caches.Match(Url))!;
        Assert.Equal((ushort)201, found.Status);
        Assert.Equal("kept", second.Wait(() => found.Text()));
        Assert.Null(second.Wait(() => second.Window.Caches.Match(Url + "?other")));
    });

    [Fact]
    public void A_cache_that_was_deleted_still_answers_the_object_that_holds_it() => WithDirectory(root =>
    {
        var p = new Page(new DirectoryStorageResolver(root));
        var cache = p.Wait(() => p.Window.Caches.Open("v1"));
        p.Wait(() => cache.Put(Url, Answer("held")));
        Assert.True(p.Wait(() => p.Window.Caches.Delete("v1")));
        Assert.False(p.Wait(() => p.Window.Caches.Has("v1")));
        Response found = p.Wait(() => cache.Match(Url))!;
        Assert.Equal("held", p.Wait(() => found.Text()));
        Assert.Null(p.Wait(() => p.Window.Caches.Match(Url)));
    });

    [Fact]
    public void A_write_the_host_refuses_is_a_quota_error_and_changes_nothing()
    {
        var storage = new Full();
        var p = new Page(storage);
        var cache = p.Wait(() => p.Window.Caches.Open("v1"));
        storage.Refuse = true;
        var error = Assert.Throws<DomException>(() => p.Wait(() => cache.Put(Url, Answer("too much"))));
        Assert.Equal("QuotaExceededError", error.Name);
        storage.Refuse = false;
        Assert.Empty(p.Wait(() => cache.Keys()));
    }

    [Fact]
    public void An_opaque_origin_is_refused_by_every_operation()
    {
        var p = new Page(new InMemoryStorageResolver(), "data:text/html,x");
        var error = Assert.Throws<DomException>(() => p.Wait(() => p.Window.Caches.Keys()));
        Assert.Equal("SecurityError", error.Name);
    }

    private sealed class Full : IStorageResolver
    {
        private readonly InMemoryStorageResolver _inner = new();

        public bool Refuse { get; set; }

        public IStorageArea Resolve(StorageLocation location) => new Area(this, _inner.Resolve(location));

        private sealed class Area(Full owner, IStorageArea inner) : IStorageArea
        {
            public ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken) =>
                mode != StorageMode.Read && owner.Refuse ? throw new IOException("full") : inner.OpenAsync(name, mode, cancellationToken);

            public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken) => inner.DeleteAsync(name, cancellationToken);

            public IAsyncEnumerable<string> ListAsync(string prefix, CancellationToken cancellationToken) => inner.ListAsync(prefix, cancellationToken);
        }
    }
}
