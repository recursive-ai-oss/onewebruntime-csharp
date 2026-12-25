using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Navigation;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// What a page sends while it is being left (<c>sendBeacon</c> and <c>fetch</c> with <c>keepalive</c>, from <c>pagehide</c>,
/// <c>visibilitychange</c> and <c>unload</c>) reaches the host, as the page that asked for it.
/// </summary>
public sealed class LeaveRequestTests
{
    public enum Leave
    {
        Navigate,
        RemoveFrame,
        ClosePage,
    }

    private sealed record Sent(string Method, Uri Url, string? Origin, string? Referrer, Uri? TopLevel, bool Keepalive)
    {
        public string Name => Method + " " + Url.PathAndQuery;
    }

    private sealed class Server : IResourceResolver
    {
        public Dictionary<string, (string Text, string? Policy)> Pages { get; } = [];

        public ConcurrentQueue<Sent> Received { get; } = new();

        // Answers to everything but pages wait for this.
        public Task Gate { get; set; } = Task.CompletedTask;

        public IEnumerable<string> Names => Received.Select(r => r.Name);

        public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Uri url = request.Url;
            if (Pages.TryGetValue(url.AbsolutePath, out (string Text, string? Policy) page))
            {
                List<KeyValuePair<string, string>> headers = [new("Content-Type", "text/html")];
                if (page.Policy is { } policy)
                {
                    headers.Add(new("Content-Security-Policy", policy));
                }

                return new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(page.Text))) { Headers = headers };
            }

            string? origin = request.Headers.FirstOrDefault(h => h.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase)).Value;
            Received.Enqueue(new Sent(request.Method, url, origin, request.Referrer?.AbsoluteUri, request.TopLevelUrl, request.Keepalive));
            await Gate.ConfigureAwait(false);
            List<KeyValuePair<string, string>> allow = [new("Access-Control-Allow-Origin", "*"), new("Access-Control-Allow-Methods", "PUT")];
            if (url.AbsolutePath == "/redirect")
            {
                allow.Add(new("Location", "/got?redirected" + url.Query.Replace('?', '-')));
                return new ResourceResponse(307) { Headers = allow };
            }

            return new ResourceResponse(204) { Headers = allow };
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            throw new ResourceResolverException("no sockets");
    }

    private sealed class Rig
    {
        private readonly ManualSynchronizationContext _sync = new();

        public Server Server { get; } = new();

        public RecordingConsole Console { get; } = new();

        public ManualClock Clock { get; } = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

        public Navigable Navigable { get; private set; } = null!;

        public void Start(bool keeps = false) => Navigable = Navigable.Create(new WebHost
        {
            Clock = Clock,
            Scheduler = Clock,
            SynchronizationContext = _sync,
            Resolver = Server,
            Console = Console,
            FreesReplacedDocuments = true,
            KeepDocument = keeps ? _ => true : null,
        });

        public void Pump(Func<bool>? until = null)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            do
            {
                _sync.RunUntilEmpty();
                Thread.Sleep(2);
            }
            while (watch.ElapsedMilliseconds < (until is null ? 60 : 5_000) && (until is null || !until()));
        }

        public void Go(string url)
        {
            Task<NavigationResult> task = Navigable.NavigateAsync(new Uri(new Uri("https://app.test/"), url));
            Pump(() => task.IsCompleted);
            Assert.True(task.IsCompleted);
            Pump();
        }

        public void Back()
        {
            Task<NavigationResult> task = Navigable.TraverseAsync(-1);
            Pump(() => task.IsCompleted);
            Pump();
        }

        public void Script(string source)
        {
            Navigable.ActiveContext.RunClassicScript(source, "test.js");
            Pump();
        }

        public void Do(Leave leave)
        {
            switch (leave)
            {
                case Leave.Navigate:
                    Go("https://next.test/next");
                    break;
                case Leave.RemoveFrame:
                    Script("document.querySelector('iframe').remove()");
                    break;
                default:
                    Navigable.Close();
                    Navigable = null!;
                    break;
            }
        }

        public string[] Said => [.. Console.Messages.Select(m => m.Text)];
    }

    // Each of the three events sends a beacon, a plain keepalive request, one that is redirected and one that needs a preflight.
    private const string SendOnLeaving = """
        const send = tag => {
            navigator.sendBeacon('/got?beacon-' + tag, 'x');
            fetch('/got?fetch-' + tag, { keepalive: true });
            fetch('/redirect?' + tag, { keepalive: true, method: 'POST', body: 'y' });
            fetch('https://other.test/got?preflighted-' + tag, { keepalive: true, method: 'PUT', body: 'z' });
        };
        addEventListener('pagehide', () => send('pagehide'));
        document.addEventListener('visibilitychange', () => { if (document.visibilityState === 'hidden') send('hidden'); });
        """;

    private const string Unload = "addEventListener('unload', () => send('unload'));";

    private static string[] Expected(params string[] tags) => [.. tags.SelectMany(tag => new[]
    {
        "POST /got?beacon-" + tag,
        "GET /got?fetch-" + tag,
        "POST /redirect?" + tag,
        "POST /got?redirected-" + tag,
        "OPTIONS /got?preflighted-" + tag,
        "PUT /got?preflighted-" + tag,
    }).Order(StringComparer.Ordinal)];

    private static void Pages(Rig rig, string script, string? policy = null)
    {
        rig.Server.Pages["/doc"] = ("<body><script>" + script + "</script>", policy);
        rig.Server.Pages["/next"] = ("<meta name=referrer content=no-referrer><p>next</p>", "connect-src 'none'");
        rig.Server.Pages["/outer"] = ("<body><iframe src=/doc></iframe>", null);
    }

    private static void Open(Rig rig, Leave leave)
    {
        rig.Go(leave == Leave.RemoveFrame ? "/outer" : "/doc");
        rig.Pump();
    }

    private static void CheckSender(IEnumerable<Sent> received)
    {
        Assert.All(received, sent =>
        {
            Assert.True(sent.Keepalive, sent.Name);
            Assert.Equal(sent.Url.Host == "other.test" ? "https://app.test/" : "https://app.test/doc", sent.Referrer);
            Assert.Equal("app.test", sent.TopLevel?.Host);
            if (sent.Method != "GET")
            {
                Assert.Equal("https://app.test", sent.Origin);
            }
        });
    }

    [Theory]
    [InlineData(Leave.Navigate, false)]
    [InlineData(Leave.RemoveFrame, false)]
    [InlineData(Leave.ClosePage, false)]
    [InlineData(Leave.Navigate, true)]
    [InlineData(Leave.RemoveFrame, true)]
    [InlineData(Leave.ClosePage, true)]
    public void What_a_leaving_page_sends_goes_out(Leave leave, bool answersLate)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig();
        Pages(rig, SendOnLeaving + Unload);
        if (answersLate)
        {
            rig.Server.Gate = gate.Task;
        }

        rig.Start();
        Open(rig, leave);
        rig.Do(leave);
        gate.TrySetResult();
        string[] expected = Expected("pagehide", "hidden", "unload");
        rig.Pump(() => rig.Server.Received.Count >= expected.Length);
        Assert.Equal(expected, rig.Server.Names.Order(StringComparer.Ordinal));
        CheckSender(rig.Server.Received);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_kept_page_sends_and_hears_the_answers_when_shown(bool answersLate)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig();
        Pages(rig, SendOnLeaving + "addEventListener('pagehide', () => fetch('/redirect?answer', { keepalive: true }).then(r => console.log('answer ' + r.status)));");
        if (answersLate)
        {
            rig.Server.Gate = gate.Task;
        }

        rig.Start(keeps: true);
        Open(rig, Leave.Navigate);
        rig.Do(Leave.Navigate);
        Assert.Single(rig.Navigable.KeptDocuments);
        gate.TrySetResult();
        string[] expected = [.. Expected("pagehide", "hidden").Concat(["GET /redirect?answer", "GET /got?redirected-answer"]).Order(StringComparer.Ordinal)];
        rig.Pump(() => rig.Server.Received.Count >= expected.Length);
        Assert.Equal(expected, rig.Server.Names.Order(StringComparer.Ordinal));
        CheckSender(rig.Server.Received);
        Assert.Empty(rig.Said);
        rig.Back();
        rig.Pump(() => rig.Said.Length > 0);
        Assert.Equal(["answer 204"], rig.Said);
    }

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void The_leaving_page_s_policy_still_holds(Leave leave)
    {
        var rig = new Rig();
        Pages(rig, SendOnLeaving + Unload, "connect-src 'self'; script-src 'unsafe-inline'");
        rig.Start();
        Open(rig, leave);
        rig.Do(leave);
        rig.Pump();
        Assert.NotEmpty(rig.Server.Received);
        Assert.DoesNotContain(rig.Server.Received, r => r.Url.Host != "app.test" && r.Method != "OPTIONS");
    }

    [Fact]
    public void What_a_frame_of_another_site_sends_on_stays_in_that_frame_s_partition_after_the_page_has_moved_on()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig();
        Pages(rig, "addEventListener('pagehide', () => fetch('/redirect?x', { keepalive: true }))");
        rig.Server.Pages["/framing"] = ("<body><iframe src=https://app.test/doc></iframe>", null);
        rig.Server.Gate = gate.Task;
        rig.Start();
        rig.Go("https://top.test/framing");
        rig.Pump();
        rig.Do(Leave.Navigate);
        gate.SetResult();
        rig.Pump(() => rig.Server.Received.Count == 2);
        Assert.Equal(["top.test", "top.test"], rig.Server.Received.Select(r => r.TopLevel?.Host));
    }

    [Theory]
    [InlineData(65536, "true")]
    [InlineData(65537, "false")]
    public void A_beacon_holds_at_most_64_KiB(int length, string expected)
    {
        var rig = new Rig();
        Pages(rig, "console.log(String(navigator.sendBeacon('/got?big', 'a'.repeat(" + length + "))))");
        rig.Start();
        rig.Go("/doc");
        rig.Pump();
        Assert.Equal([expected], rig.Said);
        Assert.Equal(expected == "true" ? 1 : 0, rig.Server.Received.Count);
    }

    [Fact]
    public void The_keepalive_limit_is_shared_by_what_is_under_way()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig();
        Pages(rig, "");
        rig.Server.Gate = gate.Task;
        rig.Start();
        rig.Go("/doc");
        const string Fetch = "fetch('/got?f', { keepalive: true, method: 'POST', body: 'a'.repeat(40000) }).then(() => console.log('sent'), e => console.log(e.name));";
        rig.Script("console.log(String(navigator.sendBeacon('/got?one', 'a'.repeat(40000))));"
            + "console.log(String(navigator.sendBeacon('/got?two', 'a'.repeat(40000))));" + Fetch
            + "fetch('/got?plain', { method: 'POST', body: 'a'.repeat(70000) })");
        Assert.Equal(["true", "false", "TypeError"], rig.Said);
        Assert.Equal(["POST /got?one", "POST /got?plain"], rig.Server.Names.Order(StringComparer.Ordinal));
        gate.SetResult();
        rig.Pump();
        rig.Script(Fetch);
        rig.Pump(() => rig.Said.Length == 4);
        Assert.Equal("sent", rig.Said[^1]);
    }

    [Theory]
    [InlineData(Leave.Navigate)]
    [InlineData(Leave.RemoveFrame)]
    [InlineData(Leave.ClosePage)]
    public void The_document_is_free_once_the_answers_are_in(Leave leave)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var rig = new Rig();
        Pages(rig, SendOnLeaving + Unload);
        rig.Server.Gate = gate.Task;
        rig.Start();
        Open(rig, leave);
        WeakReference document = Context(rig, leave);
        rig.Do(leave);
        gate.SetResult();
        rig.Pump(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            return !document.IsAlive;
        });
        Assert.False(document.IsAlive, "the document is still held");
        Assert.Equal(Expected("pagehide", "hidden", "unload").Length, rig.Server.Received.Count);
        GC.KeepAlive(rig);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Context(Rig rig, Leave leave) =>
        new(leave == Leave.RemoveFrame ? rig.Navigable.Children[0].ActiveContext : rig.Navigable.ActiveContext);

    [Fact]
    public void Closing_does_not_wait_for_a_host_that_never_answers()
    {
        var rig = new Rig();
        Pages(rig, SendOnLeaving + Unload);
        rig.Server.Gate = new TaskCompletionSource().Task;
        rig.Start();
        rig.Go("/doc");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        rig.Do(Leave.ClosePage);
        rig.Pump();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(4));
        Assert.Contains("POST /got?beacon-unload", rig.Server.Names);
    }
}
