using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

public sealed class HostSeamTests
{
    [Fact]
    public void Manual_clock_runs_timers_in_due_order_then_schedule_order_and_honours_cancel()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var log = new List<string>();
        clock.Schedule(TimeSpan.FromMilliseconds(20), () => log.Add("b@" + clock.MonotonicMilliseconds));
        clock.Schedule(TimeSpan.FromMilliseconds(10), () =>
        {
            log.Add("a@" + clock.MonotonicMilliseconds);
            clock.Schedule(TimeSpan.FromMilliseconds(5), () => log.Add("nested@" + clock.MonotonicMilliseconds));
        });
        clock.Schedule(TimeSpan.FromMilliseconds(20), () => log.Add("c@" + clock.MonotonicMilliseconds));
        clock.Schedule(TimeSpan.FromMilliseconds(15), () => log.Add("cancelled")).Dispose();
        clock.Advance(TimeSpan.FromMilliseconds(30));
        Assert.Equal(["a@10", "nested@15", "b@20", "c@20"], log);
        Assert.Equal(30, clock.MonotonicMilliseconds);
        Assert.Equal(clock.Start.AddMilliseconds(30), clock.UtcNow);
    }

    [Fact]
    public void Frame_callbacks_registered_during_a_frame_wait_for_the_next_one()
    {
        var clock = new ManualClock(DateTimeOffset.UnixEpoch);
        var frames = new List<double>();
        clock.RequestFrame(t =>
        {
            frames.Add(t);
            clock.RequestFrame(t2 => frames.Add(t2 + 1000));
        });
        clock.Advance(TimeSpan.FromMilliseconds(16));
        clock.RunFrame();
        Assert.Equal([16.0], frames);
        clock.RunFrame();
        Assert.Equal([16.0, 1016.0], frames);
    }

    [Fact]
    public async Task Default_host_denies_the_network_and_permissions_and_keeps_storage_in_memory()
    {
        var host = new WebHost();
        await Assert.ThrowsAsync<ResourceResolverException>(async () =>
            await host.Resolver.FetchAsync(new ResourceRequest(new Uri("https://example.test/"), ResourceKind.Fetch), CancellationToken.None));
        Assert.Equal(PermissionState.Denied, await host.Permissions.RequestAsync("notifications", "https://example.test", CancellationToken.None));

        var area = host.Storage.Resolve(new StorageLocation(StorageKind.LocalStorage, "https://example.test"));
        await using (var w = await area.OpenAsync("k", StorageMode.Write, CancellationToken.None))
        {
            w.Write(System.Text.Encoding.UTF8.GetBytes("v"));
        }
        using (var r = new StreamReader(await area.OpenAsync("k", StorageMode.Read, CancellationToken.None)))
        {
            Assert.Equal("v", await r.ReadToEndAsync());
        }
        // Another origin is another area.
        var other = host.Storage.Resolve(new StorageLocation(StorageKind.LocalStorage, "https://other.test"));
        await Assert.ThrowsAsync<FileNotFoundException>(async () => await other.OpenAsync("k", StorageMode.Read, CancellationToken.None));
        Assert.True(await area.DeleteAsync("k", CancellationToken.None));
    }

    [Fact]
    public void Deterministic_host_records_console_output()
    {
        var host = WebHost.Deterministic(new ManualClock(DateTimeOffset.UnixEpoch));
        host.Console.Write(new ConsoleMessage(ConsoleLevel.Warn, "careful", []));
        var recording = Assert.IsType<RecordingConsole>(host.Console);
        Assert.Equal("careful", Assert.Single(recording.Messages).Text);
    }

    [Fact]
    public void SystemScheduler_fires_a_frame_request_whose_handle_was_dropped()
    {
        using var fired = new System.Threading.ManualResetEventSlim();
        var scheduler = new RecursiveAI.OneWebRuntime.Host.SystemScheduler(RecursiveAI.OneWebRuntime.Host.SystemClock.Instance);
        // The caller keeps nothing: collection must not cancel the request.
        static void Request(RecursiveAI.OneWebRuntime.Host.SystemScheduler s, System.Threading.ManualResetEventSlim e) => _ = s.RequestFrame(_ => e.Set());
        Request(scheduler, fired);
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.True(fired.Wait(5000));
    }
}
