using System;
using System.Collections.Generic;
using System.Threading;
using RecursiveAI.OneWebRuntime;
using RecursiveAI.OneWebRuntime.Crypto;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

/// <summary>History, Location, message channels, broadcast, performance marks, navigator and Web Crypto, driven by hand on a queue context.</summary>
internal static class WindowSmoke
{
    private sealed class Queue : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback, object?)> _items = new();

        public override void Post(SendOrPostCallback d, object? state) => _items.Enqueue((d, state));

        public void Drain()
        {
            while (_items.TryDequeue(out var item))
            {
                item.Item1(item.Item2);
            }
        }
    }

    internal static string? Run()
    {
        var queue = new Queue();
        var page = new ScriptingContext(new WebHost { SynchronizationContext = queue }, new Uri("https://app.test/a"));
        Window w = page.WindowObject;
        string? failure = null;
        var log = new List<string>();
        w.PopState += _ => log.Add("pop");
        w.HashChange += _ => log.Add("hash");
        using (page.MakeCurrent())
        {
            w.History.PushState("s", "", "/b#x");
            w.Location.Hash = "#y";
            w.History.Back();
            var channel = new MessageChannel();
            channel.Port2.Message += e => log.Add("msg " + ((MessageEvent)e).Data);
            channel.Port2.Start();
            channel.Port1.PostMessage("hi");
            using var broadcast = new Disposable(new BroadcastChannel("c"));
            w.Performance.Mark("m");
            _ = w.Navigator.UserAgent;
            _ = w.Crypto.RandomUUID();
        }

        byte[] digest = [];
        var task = w.Crypto.Subtle.Digest(new Union<object, string>("SHA-256"), new byte[] { 1 });
        queue.Drain();
        if (task.IsCompletedSuccessfully)
        {
            digest = task.Result.ToArray();
        }

        if (digest.Length != 32 || string.Join(",", log) != "pop,hash,pop,msg hi,hash" || w.Location.Href != "https://app.test/b#x" || w.Performance.GetEntriesByType("mark").Count != 1)
        {
            failure = "window platform: " + string.Join(",", log) + " " + w.Location.Href;
        }

        return failure;
    }

    private sealed class Disposable(BroadcastChannel channel) : IDisposable
    {
        public void Dispose() => channel.Close();
    }
}
