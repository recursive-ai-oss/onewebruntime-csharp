using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// What a document or worker has open ends when it goes away (HTML "unloading document cleanup steps" and "destroy a document"; WebSockets
/// "make disappear"): the server sees the connection closed, no event reaches the page and the document can be collected.
/// </summary>
public sealed class ConnectionReleaseTests
{
    public enum Leave
    {
        Navigate,
        RemoveFrame,
        ClosePage,
    }

    private sealed class Channel(Server server, Uri url) : IWebSocketChannel
    {
        private readonly TaskCompletionSource<WebSocketMessage?> _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Uri Url => url;

        public ushort? Sent { get; private set; }

        public bool Disposed { get; private set; }

        public List<string> Messages { get; } = [];

        public string Protocol => "";

        // A host that does not look at the token: the engine must let go of the wait by itself.
        public ValueTask<WebSocketMessage?> ReceiveAsync(CancellationToken cancellationToken) => new(_closed.Task);

        public async ValueTask SendAsync(WebSocketMessage message, CancellationToken cancellationToken)
        {
            await server.SendGate.ConfigureAwait(false);
            lock (Messages)
            {
                Messages.Add(System.Text.Encoding.UTF8.GetString(message.Data.Span));
            }
        }

        public ValueTask CloseAsync(ushort code, string reason, CancellationToken cancellationToken)
        {
            Sent = code;
            return default;
        }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return default;
        }
    }

    // A body that has sent its first bytes and then nothing.
    private sealed class OpenBody(byte[] first) : Stream
    {
        private readonly TaskCompletionSource<int> _rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool _sent;

        public bool Closed { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent)
            {
                return new(_rest.Task);
            }

            _sent = true;
            first.CopyTo(buffer);
            return new(first.Length);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class Server : IResourceResolver
    {
        public Dictionary<string, (string Type, string Text)> Files { get; } = [];

        public ConcurrentQueue<Channel> Channels { get; } = new();

        public ConcurrentQueue<OpenBody> Bodies { get; } = new();

        public ConcurrentQueue<string> Asked { get; } = new();

        public ConcurrentQueue<string> Cancelled { get; } = new();

        public ConcurrentQueue<string> Keepalive { get; } = new();

        public Task SendGate { get; set; } = Task.CompletedTask;

        public TaskCompletionSource ConnectGate { get; } = new();

        public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            string path = request.Url.AbsolutePath;
            Asked.Enqueue(path);
            if (path.StartsWith("/hang", StringComparison.Ordinal))
            {
                if (request.Keepalive)
                {
                    Keepalive.Enqueue(path);
                }

                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Cancelled.Enqueue(path);
                    throw;
                }
            }

            if (path is "/stream" or "/events")
            {
                var body = new OpenBody(System.Text.Encoding.UTF8.GetBytes(": hi\n\n"));
                Bodies.Enqueue(body);
                return new ResourceResponse(200, body) { Headers = [new("Content-Type", "text/event-stream")] };
            }

            if (!Files.TryGetValue(path, out (string Type, string Text) file))
            {
                return new ResourceResponse(404);
            }

            return new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Text))) { Headers = [new("Content-Type", file.Type)] };
        }

        public async ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken)
        {
            if (url.AbsolutePath == "/late")
            {
                // A host that does not look at the token and answers after the document is gone.
                await ConnectGate.Task;
            }

            var channel = new Channel(this, url);
            Channels.Enqueue(channel);
            return channel;
        }
    }

    private sealed class Rig
    {
        private readonly ManualSynchronizationContext _sync = new();

        public Server Server { get; } = new();

        public RecordingConsole Console { get; } = new();

        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public Navigable Navigable { get; private set; } = null!;

        // A closed page is its host's to let go of.
        public void Close()
        {
            Navigable.Close();
            Navigable = null!;
        }

        public bool Keeps { get; init; }

        public void Start()
        {
            Navigable = Navigable.Create(new WebHost
            {
                Clock = Clock,
                Scheduler = Clock,
                SynchronizationContext = _sync,
                Resolver = Server,
                Console = Console,
                FreesReplacedDocuments = true,
                KeepDocument = Keeps ? _ => true : null,
                ImageDecoder = new NavigationTests.OnePixel(),
            });
        }

        public void Pump(Func<bool>? until = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                _sync.RunUntilEmpty();
                Thread.Sleep(2);
            }
            while (watch.ElapsedMilliseconds < (until is null ? 60 : 10_000) && (until is null || !until()));
        }

        public void Go(string path)
        {
            Task<NavigationResult> task = Navigable.NavigateAsync(new Uri("https://app.test" + path));
            Pump(() => task.IsCompleted);
            Assert.True(task.IsCompleted);
        }

        public void Script(string source)
        {
            Navigable.ActiveContext.RunClassicScript(source, "test.js");
            Pump();
        }
    }

    private static void Page(Rig rig, string script)
    {
        rig.Server.Files["/doc"] = ("text/html", "<body><script>const said = w => console.log('event ' + w);\n" + script + "</script>");
        rig.Server.Files["/next"] = ("text/html", "<p>next</p>");
        rig.Server.Files["/outer"] = ("text/html", "<body><iframe src=/doc></iframe>");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Open(Rig rig, Leave leave, Func<Server, bool> opened)
    {
        // Not until it has loaded: what is opened may hold load back.
        _ = rig.Navigable.NavigateAsync(new Uri(leave == Leave.RemoveFrame ? "https://app.test/outer" : "https://app.test/doc"));
        rig.Pump(() => opened(rig.Server));
        Assert.True(opened(rig.Server), "nothing was opened: " + string.Join(" | ", rig.Console.Messages.Select(m => m.Text)));
        rig.Pump();
        ScriptingContext document = leave == Leave.RemoveFrame ? rig.Navigable.Children[0].ActiveContext : rig.Navigable.ActiveContext;
        return new WeakReference(document);
    }

    // Leaves the document that <paramref name="script"/> ran in and checks that the connection ended, silently, and that the document is free.
    private static void Check(Leave leave, string script, Func<Server, bool> opened, Func<Server, bool> ended, Action<Rig>? arrange = null)
    {
        var rig = new Rig();
        Page(rig, script);
        arrange?.Invoke(rig);
        rig.Start();
        WeakReference document = Open(rig, leave, opened);
        int before = rig.Console.Messages.Count;
        switch (leave)
        {
            case Leave.Navigate:
                rig.Go("/next");
                break;
            case Leave.RemoveFrame:
                rig.Script("document.querySelector('iframe').remove()");
                break;
            default:
                rig.Close();
                break;
        }

        rig.Pump(() => ended(rig.Server));
        Assert.True(ended(rig.Server), "still open");
        rig.Pump();
        Assert.DoesNotContain(rig.Console.Messages.Skip(before), m => m.Text.StartsWith("event", StringComparison.Ordinal));
        rig.Pump(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !document.IsAlive;
        });
        Assert.False(document.IsAlive, "the document is still held");
        GC.KeepAlive(rig);
    }

    private const string Listen = "s.onopen = () => {}; s.onclose = () => said('close'); s.onerror = () => said('error'); s.onmessage = () => said('message');";

    private static bool Gone(Server server) => !server.Channels.IsEmpty && server.Channels.All(c => c.Sent == 1001 && c.Disposed);

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void An_open_socket_is_closed_as_going_away(Leave leave) =>
        Check(leave, "const s = new WebSocket('wss://app.test/s'); " + Listen, s => !s.Channels.IsEmpty, Gone);

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void A_socket_still_connecting_is_closed_when_it_arrives(Leave leave)
    {
        var rig = new Rig();
        Page(rig, "const s = new WebSocket('wss://app.test/late'); " + Listen);
        rig.Start();
        WeakReference document = Open(rig, leave, static _ => true);
        LeaveBy(rig, leave);
        rig.Pump(() =>
        {
            GC.Collect();
            return !document.IsAlive;
        });
        Assert.False(document.IsAlive, "the document is held by the handshake");
        rig.Server.ConnectGate.SetResult();
        rig.Pump(() => Gone(rig.Server));
        Assert.True(Gone(rig.Server), "still open");
        Assert.DoesNotContain(rig.Console.Messages, m => m.Text.StartsWith("event", StringComparison.Ordinal));
    }

    private static void LeaveBy(Rig rig, Leave leave)
    {
        switch (leave)
        {
            case Leave.Navigate:
                rig.Go("/next");
                break;
            case Leave.RemoveFrame:
                rig.Script("document.querySelector('iframe').remove()");
                break;
            default:
                rig.Close();
                break;
        }
    }

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.ClosePage)]
    public void What_send_had_queued_goes_out_before_the_close(Leave leave)
    {
        var gate = new TaskCompletionSource();
        var rig = new Rig();
        Page(rig, "const s = new WebSocket('wss://app.test/s'); s.onopen = () => { s.send('a'); s.send('b'); }; s.onclose = () => said('close');");
        rig.Server.SendGate = gate.Task;
        rig.Start();
        WeakReference document = Open(rig, leave, s => !s.Channels.IsEmpty);
        LeaveBy(rig, leave);
        rig.Pump(() =>
        {
            GC.Collect();
            return !document.IsAlive;
        });
        Assert.False(document.IsAlive, "the document is held by a send");
        Assert.True(rig.Server.Channels.TryPeek(out Channel? channel));
        Assert.Null(channel.Sent);
        gate.SetResult();
        rig.Pump(() => Gone(rig.Server));
        Assert.True(Gone(rig.Server), "still open");
        Assert.Equal(["a", "b"], channel.Messages);
    }

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void An_event_stream_is_closed(Leave leave) =>
        Check(leave, "const s = new EventSource('/events'); " + Listen, s => !s.Bodies.IsEmpty, s => s.Bodies.All(b => b.Closed));

    [Theory]
    [InlineData(Leave.Navigate, "fetch('/hang').then(() => said('ok'), () => said('failed'))")]
    [InlineData(Leave.RemoveFrame, "fetch('/hang').then(() => said('ok'), () => said('failed'))")]
    [InlineData(Leave.ClosePage, "fetch('/hang').then(() => said('ok'), () => said('failed'))")]
    [InlineData(Leave.Navigate, "const x = new XMLHttpRequest(); x.onabort = x.onerror = x.onloadend = () => said('xhr'); x.open('GET', '/hang'); x.send()")]
    [InlineData(Leave.RemoveFrame, "const x = new XMLHttpRequest(); x.onabort = x.onerror = x.onloadend = () => said('xhr'); x.open('GET', '/hang'); x.send()")]
    [InlineData(Leave.ClosePage, "const i = new Image(); i.onerror = i.onload = () => said('image'); i.src = '/hang.png'")]
    [InlineData(Leave.Navigate, "const i = new Image(); i.onerror = i.onload = () => said('image'); i.src = '/hang.png'")]
    [InlineData(Leave.Navigate, "const e = document.createElement('script'); e.onerror = e.onload = () => said('script'); e.src = '/hang.js'; document.body.append(e)")]
    [InlineData(Leave.RemoveFrame, "const e = document.createElement('link'); e.rel = 'stylesheet'; e.onerror = e.onload = () => said('sheet'); e.href = '/hang.css'; document.body.append(e)")]
    [InlineData(Leave.Navigate, "import('/hang.mjs').then(() => said('ok'), () => said('failed'))")]
    public void A_request_under_way_is_cancelled(Leave leave, string script) =>
        Check(leave, script, s => s.Asked.Any(p => p.StartsWith("/hang", StringComparison.Ordinal)), s => !s.Cancelled.IsEmpty);

    [Theory]
    [InlineData(Leave.Navigate, "fetch('/stream').then(r => r.text()).then(() => said('ok'), () => said('failed'))")]
    [InlineData(Leave.RemoveFrame, "fetch('/stream').then(r => r.text()).then(() => said('ok'), () => said('failed'))")]
    [InlineData(Leave.ClosePage, "const x = new XMLHttpRequest(); x.onabort = x.onerror = x.onloadend = () => said('xhr'); x.open('GET', '/stream'); x.send()")]
    [InlineData(Leave.Navigate, "fetch('/stream').then(r => window.kept = r)")]
    public void A_response_body_is_closed(Leave leave, string script) =>
        Check(leave, script, s => !s.Bodies.IsEmpty, s => s.Bodies.All(b => b.Closed));

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.ClosePage)]
    public void A_keepalive_request_goes_on(Leave leave)
    {
        var rig = new Rig();
        Page(rig, "fetch('/hang', { keepalive: true })");
        rig.Start();
        rig.Go("/doc");
        LeaveBy(rig, leave);
        rig.Pump();
        Assert.Equal(["/hang"], rig.Server.Keepalive);
        Assert.Empty(rig.Server.Cancelled);
    }

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void A_dedicated_worker_ends_with_its_sockets_streams_and_requests(Leave leave) =>
        Check(
            leave,
            "const w = new Worker('/worker.js'); w.onmessage = () => said('message'); w.onerror = () => said('error')",
            s => !s.Channels.IsEmpty && !s.Bodies.IsEmpty && s.Asked.Contains("/hang"),
            s => Gone(s) && s.Bodies.All(b => b.Closed) && !s.Cancelled.IsEmpty,
            rig => rig.Server.Files["/worker.js"] = ("text/javascript",
                "new WebSocket('wss://app.test/w'); new EventSource('/events'); fetch('/hang'); setInterval(() => {}, 5); new BroadcastChannel('b'); new MessageChannel().port1.onmessage = () => {}"));

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void A_shared_worker_ends_with_its_last_document(Leave leave) =>
        Check(
            leave,
            "const w = new SharedWorker('/shared.js'); w.port.onmessage = () => said('message')",
            s => !s.Channels.IsEmpty,
            Gone,
            rig => rig.Server.Files["/shared.js"] = ("text/javascript", "new WebSocket('wss://app.test/w'); onconnect = e => e.ports[0].postMessage(1)"));

    [Fact]
    public void A_shared_worker_that_lives_on_does_not_hold_the_document_that_made_it()
    {
        var rig = new Rig();
        Page(rig, "const w = new SharedWorker('/shared.js'); w.port.start()");
        rig.Server.Files["/shared.js"] = ("text/javascript", "new WebSocket('wss://app.test/w'); onconnect = e => e.ports[0].postMessage(1)");
        rig.Server.Files["/two"] = ("text/html", "<body><iframe src=/doc></iframe><iframe id=other></iframe>");
        rig.Start();
        rig.Go("/two");
        rig.Pump(() => !rig.Server.Channels.IsEmpty);
        rig.Script("document.getElementById('other').src = '/doc'");
        rig.Pump(() => rig.Navigable.Children[1].ActiveContext.DocumentUrl.AbsolutePath == "/doc");
        rig.Pump();
        WeakReference creator = Context(rig, 0);
        rig.Script("document.querySelector('iframe').remove()");
        rig.Pump(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !creator.IsAlive;
        });
        Assert.False(creator.IsAlive, "the shared worker holds its creator");
        Assert.True(rig.Server.Channels.TryPeek(out Channel? channel));
        Assert.Null(channel.Sent);
        rig.Close();
        rig.Pump(() => Gone(rig.Server));
        Assert.True(Gone(rig.Server), "still open");
    }

    private static Rig Keeping(string script)
    {
        var rig = new Rig { Keeps = true };
        Page(rig, script + "; addEventListener('pageshow', e => { if (e.persisted) said('shown ' + (window.s ? s.readyState : '')) })");
        rig.Start();
        rig.Go("/doc");
        return rig;
    }

    private static string[] Said(Rig rig) => [.. rig.Console.Messages.Select(m => m.Text).Where(t => t.StartsWith("event", StringComparison.Ordinal))];

    private static void Back(Rig rig)
    {
        Task<NavigationResult> back = rig.Navigable.TraverseAsync(-1);
        rig.Pump(() => back.IsCompleted);
        rig.Pump();
    }

    [Theory]
    [InlineData("onopen", "event shown 1|event error|event close 1006 false")]
    [InlineData("close", "event shown 2|event close 1005 true")]
    public void A_kept_page_holds_no_socket_and_hears_of_it_when_shown(string then, string expected)
    {
        Rig rig = Keeping("window.s = new WebSocket('wss://app.test/s'); s.onerror = () => said('error'); s.onclose = e => said('close ' + e.code + ' ' + e.wasClean)"
            + (then == "close" ? "; addEventListener('pagehide', () => s.close())" : ""));
        rig.Pump(() => !rig.Server.Channels.IsEmpty);
        rig.Pump();
        rig.Go("/next");
        Assert.Single(rig.Navigable.KeptDocuments);
        Assert.True(rig.Server.Channels.TryPeek(out Channel? channel));
        rig.Pump(() => channel.Disposed);
        Assert.True(channel.Disposed);
        Assert.Equal(then == "close" ? (ushort)1005 : (ushort)1001, channel.Sent);
        Assert.Empty(Said(rig));
        Back(rig);
        Assert.Equal(expected.Split('|'), Said(rig));
    }

    [Fact]
    public void A_kept_page_holds_no_connecting_socket()
    {
        Rig rig = Keeping("window.s = new WebSocket('wss://app.test/late'); s.onerror = () => said('error'); s.onclose = e => said('close ' + e.code)");
        rig.Go("/next");
        Assert.Single(rig.Navigable.KeptDocuments);
        rig.Server.ConnectGate.SetResult();
        rig.Pump(() => Gone(rig.Server));
        Assert.True(Gone(rig.Server), "still open");
        Assert.Empty(Said(rig));
        Back(rig);
        Assert.Equal(["event shown 0", "event error", "event close 1006"], Said(rig));
    }

    [Fact]
    public void A_kept_page_makes_its_event_stream_again_without_an_event()
    {
        Rig rig = Keeping("window.s = new EventSource('/events'); s.onopen = () => said('open'); s.onerror = () => said('error')");
        rig.Pump(() => Said(rig).Length > 0);
        rig.Go("/next");
        Assert.Single(rig.Navigable.KeptDocuments);
        rig.Pump(() => rig.Server.Bodies.All(b => b.Closed));
        Assert.True(rig.Server.Bodies.All(b => b.Closed), "still open");
        Back(rig);
        rig.Pump(() => rig.Server.Bodies.Count == 2);
        rig.Pump();
        Assert.Equal(2, rig.Server.Bodies.Count);
        Assert.Equal(["event open", "event shown 1"], Said(rig));
        rig.Close();
        rig.Pump(() => rig.Server.Bodies.All(b => b.Closed));
        Assert.True(rig.Server.Bodies.All(b => b.Closed), "still open");
    }

    [Theory]
    [InlineData("fetch('/hang')")]
    [InlineData("const x = new XMLHttpRequest(); x.open('GET', '/hang'); x.send()")]
    [InlineData("fetch('/stream').then(r => r.text())")]
    public void A_page_with_a_request_under_way_is_not_kept(string script)
    {
        Rig rig = Keeping(script);
        rig.Pump();
        rig.Go("/next");
        Assert.Empty(rig.Navigable.KeptDocuments);
        rig.Pump(() => !rig.Server.Cancelled.IsEmpty || rig.Server.Bodies.Any(b => b.Closed));
        Assert.True(!rig.Server.Cancelled.IsEmpty || rig.Server.Bodies.Any(b => b.Closed), "still open");
    }

    [Fact]
    public void A_shared_worker_script_on_its_way_outlives_the_document_that_asked()
    {
        var rig = new Rig();
        Page(rig, "const w = new SharedWorker('/hang.js')");
        rig.Start();
        rig.Go("/outer");
        rig.Pump(() => rig.Server.Asked.Contains("/hang.js"));
        rig.Script("window.other = new SharedWorker('/hang.js'); document.querySelector('iframe').remove()");
        Assert.Empty(rig.Server.Cancelled);
        rig.Close();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Context(Rig rig, int frame) => new(rig.Navigable.Children[frame].ActiveContext);

    [Theory]
    [InlineData("new BroadcastChannel('b').onmessage = () => said('message')")]
    [InlineData("const c = new MessageChannel(); c.port1.onmessage = () => said('message'); parent.postMessage(1, '*', [c.port2])")]
    [InlineData("setTimeout(() => said('timer'), 60000); setInterval(() => {}, 60000); requestIdleCallback(() => {}, { timeout: 60000 }); requestAnimationFrame(() => {})")]
    [InlineData("const r = indexedDB.open('d'); r.onsuccess = () => { window.db = r.result; fetch('/stream') }")]
    [InlineData("navigator.locks.request('l', () => { fetch('/stream'); return new Promise(() => {}) })")]
    public void Nothing_else_holds_a_removed_frame(string script)
    {
        bool waits = script.Contains("/stream", StringComparison.Ordinal);
        Check(
            Leave.RemoveFrame,
            script,
            s => !waits || !s.Bodies.IsEmpty,
            s => s.Bodies.All(b => b.Closed),
            rig => rig.Server.Files["/outer"] = ("text/html", "<body><script>function take(p) { window.port = p; p.onmessage = () => {} } addEventListener('message', e => take(e.ports[0]))</script><iframe src=/doc></iframe>"));
    }
}
