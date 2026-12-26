using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;
using Xunit;
using HtmlStorage = RecursiveAI.OneWebRuntime.Html.Storage;

namespace RecursiveAI.OneWebRuntime.Tests.Storage;

/// <summary>Documents of one origin on their own threads share one Web Storage area: nothing may be lost, torn or thrown.</summary>
public class WebStorageThreadingTests
{
    private const string Origin = "https://threads.test";

    private static WebStorageArea Local(InMemoryStorageResolver r, string origin = Origin) =>
        WebStorageRegistry.For(r).Get(StorageKind.LocalStorage, origin, "");

    // What a fresh process would read from the host's blobs.
    private static WebStorageArea Reopen(InMemoryStorageResolver r) => new(r.Resolve(new StorageLocation(StorageKind.LocalStorage, Origin)));

    [Fact]
    public async Task Two_loops_writing_reading_and_removing_at_once_lose_nothing()
    {
        const int count = 20_000;
        var resolver = new InMemoryStorageResolver();
        using var one = new LoopThread();
        using var two = new LoopThread();
        int heardByOne = 0, heardByTwo = 0;
        HtmlStorage first = one.Run(() => new HtmlStorage(Local(resolver), "https://threads.test/1", one.Loop, (_, _) => heardByOne++));
        HtmlStorage second = two.Run(() => new HtmlStorage(Local(resolver), "https://threads.test/2", two.Loop, (_, _) => heardByTwo++));

        using var start = new Barrier(2);
        void Write(HtmlStorage s, string prefix)
        {
            start.SignalAndWait();
            for (int i = 0; i < count; i++)
            {
                s.SetItem(prefix + i, "x");
                s.SetItem(prefix + "t" + i, "temporary");
                Assert.Equal("x", s.GetItem(prefix + i));
                _ = s.Key(s.Length - 1);
                if (i % 512 == 0)
                {
                    foreach (string key in s.SupportedPropertyNames)
                    {
                        Assert.NotNull(key);
                    }
                }
                s.RemoveItem(prefix + "t" + i);
            }
        }

        Task a = one.Start(() => Write(first, "a"));
        Task b = two.Start(() => Write(second, "b"));
        await Task.WhenAll(a, b);
        // A task queued now runs after every event task queued above.
        one.Run(() => 0);
        two.Run(() => 0);

        Assert.Equal((uint)(2 * count), first.Length);
        Assert.Equal(3 * count, heardByOne);
        Assert.Equal(3 * count, heardByTwo);
        one.Run(() => { first.Area.Flush(); return 0; });
        two.Run(() => { second.Area.Flush(); return 0; });
        Assert.Equal(2 * count, Reopen(resolver).Count);
        Assert.Empty(one.Errors);
        Assert.Empty(two.Errors);
    }

    [Fact]
    public async Task Events_arrive_once_each_in_the_order_of_the_writes_with_the_values_of_that_moment()
    {
        const int count = 20_000;
        var resolver = new InMemoryStorageResolver();
        using var one = new LoopThread();
        using var two = new LoopThread();
        using var three = new LoopThread();
        var seen = new List<StorageChange>();
        WebStorageArea area = Local(resolver);
        var watcher = new object();
        area.Subscribe(watcher, three.Loop, seen.Add);
        object first = new(), second = new();
        area.Subscribe(first, one.Loop, _ => { });
        area.Subscribe(second, two.Loop, _ => { });

        using var start = new Barrier(2);
        void Write(object source, string prefix)
        {
            start.SignalAndWait();
            for (int i = 0; i < count; i++)
            {
                area.Set("k", prefix + i, prefix, source);
            }
        }

        await Task.WhenAll(one.Start(() => Write(first, "a")), two.Start(() => Write(second, "b")));
        three.Run(() => 0);

        Assert.Equal(2 * count, seen.Count);
        for (int i = 1; i < seen.Count; i++)
        {
            Assert.Equal(seen[i - 1].NewValue, seen[i].OldValue);
        }
        Assert.Equal(area.Get("k"), seen[^1].NewValue);
        Assert.Equal(Enumerable.Range(0, count).Select(i => "a" + i), seen.Where(c => c.Url == "a").Select(c => c.NewValue!));
    }

    [Fact]
    public async Task Two_loops_creating_the_same_keys_save_a_blob_that_loads_whole()
    {
        const int count = 2_000;
        var resolver = new InMemoryStorageResolver();
        using var one = new LoopThread();
        using var two = new LoopThread();
        WebStorageArea area = Local(resolver);
        for (int round = 0; round < 20; round++)
        {
            area.Clear("u", null);
            using var start = new Barrier(2);
            void Write()
            {
                start.SignalAndWait();
                for (int i = 0; i < count; i++)
                {
                    area.Set("k" + i, "v", "u", null);
                }
            }

            await Task.WhenAll(one.Start(Write), two.Start(Write));
            area.Flush();
            Assert.Equal(count, area.Count);
            Assert.Equal(count, Reopen(resolver).Count);
        }
    }

    [Fact]
    public void Areas_of_many_origins_opened_at_once_are_one_each()
    {
        var resolver = new InMemoryStorageResolver();
        const int origins = 2_000;
        var got = new WebStorageArea[4][];
        var threads = new Thread[got.Length];
        var errors = new ConcurrentQueue<Exception>();
        using var start = new Barrier(got.Length);
        for (int t = 0; t < threads.Length; t++)
        {
            int n = t;
            got[n] = new WebStorageArea[origins];
            threads[n] = new Thread(() =>
            {
                try
                {
                    start.SignalAndWait();
                    for (int i = 0; i < origins; i++)
                    {
                        got[n][i] = Local(resolver, "https://o" + i + ".test");
                    }
                }
                catch (Exception e)
                {
                    errors.Enqueue(e);
                }
            });
            threads[n].Start();
        }
        foreach (Thread thread in threads)
        {
            thread.Join();
        }

        Assert.Empty(errors);
        for (int t = 1; t < got.Length; t++)
        {
            for (int i = 0; i < origins; i++)
            {
                Assert.Same(got[0][i], got[t][i]);
            }
        }
    }

    [Fact]
    public void A_write_is_saved_by_its_own_loop_even_when_another_loop_has_not_run_its_save()
    {
        var resolver = new InMemoryStorageResolver();
        var busy = new StubLoop();
        var idle = new StubLoop();
        WebStorageArea area = Local(resolver);
        object first = new(), second = new();
        area.Subscribe(first, busy, _ => { });
        area.Subscribe(second, idle, _ => { });

        area.Set("a", "1", "u", first);
        area.Set("b", "2", "u", second);
        idle.RunUntilIdle();

        Assert.Equal(2, Reopen(resolver).Count);
    }

    [Fact]
    public void A_watcher_that_cannot_be_reached_stops_neither_the_other_events_nor_the_save()
    {
        var resolver = new InMemoryStorageResolver();
        WebStorageArea area = Local(resolver);
        var loop = new StubLoop();
        object writer = new(), gone = new(), other = new();
        var heard = new List<string?>();
        area.Subscribe(writer, loop, _ => { });
        area.Subscribe(gone, new HtmlEventLoop(new Refusing()), _ => { });
        area.Subscribe(other, loop, c => heard.Add(c.Key));

        area.Set("a", "1", "u", writer);
        area.Set("b", "2", "u", writer);
        loop.RunUntilIdle();

        Assert.Equal(["a", "b"], heard);
        Assert.Equal(2, Reopen(resolver).Count);
    }

    [Fact]
    public void A_writer_whose_loop_refuses_the_post_saves_at_once_every_time()
    {
        var resolver = new InMemoryStorageResolver();
        WebStorageArea area = Local(resolver);
        var writer = new object();
        area.Subscribe(writer, new HtmlEventLoop(new Refusing()), _ => { });

        area.Set("a", "1", "u", writer);
        Assert.Equal(1, Reopen(resolver).Count);
        area.Set("b", "2", "u", writer);
        Assert.Equal(2, Reopen(resolver).Count);
    }

    // The context of a thread that has ended.
    private sealed class Refusing : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => throw new InvalidOperationException("The thread has ended.");
    }

    [Fact]
    public void A_slow_save_never_overwrites_a_later_one_with_older_content()
    {
        var host = new SlowFirstWrite();
        var area = new WebStorageArea(host);
        var loop = new StubLoop();
        var writer = new object();
        area.Subscribe(writer, loop, _ => { });

        area.Set("k", "old", "u", writer);
        var first = new Thread(area.Flush);
        first.Start();
        Assert.True(host.Writing.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        area.Set("k", "new", "u", writer);
        var second = new Thread(area.Flush);
        second.Start();
        // The second save either finishes now or waits for the first.
        second.Join(TimeSpan.FromMilliseconds(500));
        host.Release.Set();
        first.Join();
        second.Join();

        Assert.Equal("new", new WebStorageArea(host).Get("k"));
    }

    [Theory]
    [InlineData(3, "a,1;b,2;a,3")]        // one key twice, as two unguarded writers could store it
    [InlineData(9, "a,3;b,2")]            // fewer entries than announced
    [InlineData(1, "a,3;b,2")]            // more entries than announced
    [InlineData(3, "a,3;b,2;!")]          // ends in the middle of an entry
    public void A_damaged_blob_loads_what_is_readable_and_takes_new_writes(int announced, string entries)
    {
        var resolver = new InMemoryStorageResolver();
        Save(resolver, announced, entries);

        WebStorageArea area = Local(resolver);
        Assert.Equal(["a", "b"], area.Keys());
        Assert.Equal("3", area.Get("a"));
        Assert.Equal("2", area.Get("b"));
        Assert.Equal(4, area.UsedUnits);
        area.Set("c", "4", "u", null);
        Assert.Equal(3, Reopen(resolver).Count);
    }

    [Fact]
    public void A_blob_over_the_quota_is_kept_and_can_be_shrunk()
    {
        var resolver = new InMemoryStorageResolver();
        string half = new('x', (int)(WebStorageArea.QuotaUnits / 2));
        Save(resolver, 2, "a," + half + ";b," + half);

        WebStorageArea area = Local(resolver);
        Assert.Equal(2, area.Count);
        Assert.Equal("QuotaExceededError", Assert.Throws<DomError>(() => area.Set("c", "4", "u", null)).Name);
        area.Set("a", "small", "u", null);
        area.Set("b", "small", "u", null);
        area.Set("c", "4", "u", null);
        Assert.Equal(3, Reopen(resolver).Count);
    }

    // Entries are "key,value" separated by ';'; "!" stands for a length that runs past the end.
    private static void Save(InMemoryStorageResolver resolver, int announced, string entries)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(0x3153574F);
            w.Write(announced);
            foreach (string entry in entries.Split(';'))
            {
                if (entry == "!")
                {
                    w.Write(1000);
                    continue;
                }
                foreach (string s in entry.Split(','))
                {
                    w.Write(s.Length);
                    foreach (char c in s)
                    {
                        w.Write((ushort)c);
                    }
                }
            }
        }

        using Stream stream = resolver.Resolve(new StorageLocation(StorageKind.LocalStorage, Origin))
            .OpenAsync("webstorage-v1", StorageMode.Write, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        stream.Write(ms.ToArray());
    }

    // A host whose first write stalls, as a slow disk may.
    private sealed class SlowFirstWrite : IStorageArea
    {
        private readonly IStorageArea _inner = new InMemoryStorageResolver().Resolve(new StorageLocation(StorageKind.LocalStorage, Origin));
        private int _writes;

        public ManualResetEventSlim Writing { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public ValueTask<Stream> OpenAsync(string name, StorageMode mode, CancellationToken cancellationToken)
        {
            if (mode == StorageMode.Write && Interlocked.Increment(ref _writes) == 1)
            {
                Writing.Set();
                Release.Wait(cancellationToken);
            }
            return _inner.OpenAsync(name, mode, cancellationToken);
        }

        public ValueTask<bool> DeleteAsync(string name, CancellationToken cancellationToken) => _inner.DeleteAsync(name, cancellationToken);

        public IAsyncEnumerable<string> ListAsync(string prefix, CancellationToken cancellationToken) => _inner.ListAsync(prefix, cancellationToken);
    }

    // One thread with an event loop on it, as a tab has.
    private sealed class LoopThread : IDisposable
    {
        private readonly Context _context = new();
        private readonly Thread _thread;

        public LoopThread()
        {
            Loop = new HtmlEventLoop(_context);
            _thread = new Thread(_context.Pump) { IsBackground = true };
            _thread.Start();
        }

        public HtmlEventLoop Loop { get; }

        /// <summary>What the loop's tasks threw.</summary>
        public ConcurrentQueue<Exception> Errors => _context.Errors;

        public Task Start(Action steps)
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Loop.QueueTask(TaskSource.Miscellaneous, () =>
            {
                try
                {
                    steps();
                    done.SetResult();
                }
                catch (Exception e)
                {
                    done.SetException(e);
                }
            });
            return done.Task;
        }

        /// <summary>Runs as a task behind those of the same source queued before; returns once the loop has no event task left.</summary>
        public T Run<T>(Func<T> steps)
        {
            T result = default!;
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Attempt() => Loop.QueueTask(TaskSource.DomManipulation, () =>
            {
                result = steps();
                done.SetResult();
            });
            Attempt();
            done.Task.GetAwaiter().GetResult();
            return result;
        }

        public void Dispose()
        {
            _context.Complete();
            _thread.Join();
            _context.Dispose();
        }

        private sealed class Context : SynchronizationContext, IDisposable
        {
            private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new();

            public ConcurrentQueue<Exception> Errors { get; } = new();

            public override void Post(SendOrPostCallback d, object? state)
            {
                if (!_queue.IsAddingCompleted)
                {
                    _queue.Add((d, state));
                }
            }

            public void Complete() => _queue.CompleteAdding();

            public void Dispose() => _queue.Dispose();

            public void Pump()
            {
                SetSynchronizationContext(this);
                foreach ((SendOrPostCallback d, object? s) in _queue.GetConsumingEnumerable())
                {
                    try
                    {
                        d(s);
                    }
                    catch (Exception e)
                    {
                        Errors.Enqueue(e);
                    }
                }
            }
        }
    }
}
