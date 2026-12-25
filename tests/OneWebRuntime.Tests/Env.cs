using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>A resolver that serves strings, can hold a response until the test releases it, and records what was asked.</summary>
internal sealed class TestResolver : IResourceResolver
{
    private readonly Dictionary<string, (string Body, string Type, int Status)> _files = [];
    private readonly Dictionary<string, TaskCompletionSource> _gates = [];

    public List<string> Requests { get; } = [];

    public List<ResourceRequest> Sent { get; } = [];

    public TestResolver Add(string url, string body, string type = "text/javascript", int status = 200)
    {
        _files[url] = (body, type, status);
        return this;
    }

    /// <summary>URLs answered with <c>X-Content-Type-Options: nosniff</c>.</summary>
    public HashSet<string> NoSniff { get; } = [];

    private readonly Dictionary<string, KeyValuePair<string, string>> _headers = [];

    public Dictionary<string, KeyValuePair<string, string>> ExtraHeaders { get; } = [];

    public TestResolver Headers(string url, KeyValuePair<string, string> header)
    {
        _headers[url] = header;
        return this;
    }

    /// <summary>Holds the response for <paramref name="url"/> until the returned source is completed.</summary>
    public TaskCompletionSource Hold(string url)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gates[url] = tcs;
        return tcs;
    }

    public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        string key = request.Url.AbsoluteUri;
        Requests.Add(key);
        Sent.Add(request);
        if (_gates.TryGetValue(key, out TaskCompletionSource? gate))
        {
            await gate.Task.ConfigureAwait(false);
        }
        if (!_files.TryGetValue(key, out var file))
        {
            throw new ResourceResolverException("no such file: " + key);
        }
        var headers = new List<KeyValuePair<string, string>>();
        if (file.Type.Length > 0)
        {
            headers.Add(new KeyValuePair<string, string>("Content-Type", file.Type));
        }
        if (NoSniff.Contains(key))
        {
            headers.Add(new KeyValuePair<string, string>("X-Content-Type-Options", "nosniff"));
        }

        if (_headers.TryGetValue(key, out KeyValuePair<string, string> extra))
        {
            headers.Add(extra);
        }
        if (ExtraHeaders.TryGetValue(key, out KeyValuePair<string, string> more))
        {
            headers.Add(more);
        }
        return new ResourceResponse(file.Status, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Body))) { Headers = headers, FinalUrl = request.Url };
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        throw new ResourceResolverException("no sockets");
}

internal sealed class CountingCommit : ICommitParticipant
{
    public int Count { get; private set; }

    public void Commit() => Count++;
}

/// <summary>A deterministic page: manual clock, manual host context, recording console, a resolver and a script environment.</summary>
internal sealed class Env
{
    public const string PageUrl = "https://app.test/index.html";

    public Env(MutableDocument? document = null, IResourceResolver? resolver = null, TimeSpan scriptTimeout = default, ILayoutProviderFactory? layout = null, PreparedScriptCache? scripts = null, IImageDecoder? images = null, bool prepareScripts = true)
    {
        Clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Host = new ManualSynchronizationContext();
        Console = new RecordingConsole();
        Resolver = resolver as TestResolver ?? new TestResolver();
        var host = new WebHost
        {
            Clock = Clock,
            Scheduler = Clock,
            Console = Console,
            SynchronizationContext = Host,
            Resolver = resolver ?? Resolver,
            ScriptTimeout = scriptTimeout,
            Layout = layout,
            ImageDecoder = images,
            PreparedScripts = prepareScripts ? scripts ?? new PreparedScriptCache() : null,
        };
        Document = document;
        Page = new ScriptingContext(host, new Uri(PageUrl), document);
        Commits = new CountingCommit();
        Page.Loop.AddCommitParticipant(Commits);
        JsRealm js = Page.Realm.Js;
        js.DefineData(js.Global, "log", JsValue.FromObject(js.NewFunction("log", 1, (_, a) =>
        {
            var parts = new List<string>();
            foreach (JsValue v in a)
            {
                parts.Add(js.ToDisplayString(v));
            }
            Log.Add(string.Join(' ', parts));
            return JsValue.Undefined;
        })), JsAttributes.Method);
        js.DefineData(js.Global, "now", JsValue.FromObject(js.NewFunction("now", 0, (_, _) => JsValue.FromNumber(Clock.MonotonicMilliseconds))), JsAttributes.Method);
    }

    public ManualClock Clock { get; }

    public ManualSynchronizationContext Host { get; }

    public RecordingConsole Console { get; }

    public TestResolver Resolver { get; }

    public ScriptingContext Page { get; }

    public MutableDocument? Document { get; }

    public CountingCommit Commits { get; }

    public List<string> Log { get; } = [];

    /// <summary>Runs host-context callbacks until nothing is waiting.</summary>
    public void Run() => Host.RunUntilEmpty();

    /// <summary>Waits (bounded) for work that arrives from another thread, such as a task continuation, then runs the loop until quiet.</summary>
    public void WaitAndRun()
    {
        SpinWait.SpinUntil(() => Host.Pending > 0, TimeSpan.FromSeconds(5));
        Run();
    }

    /// <summary>
    /// Runs the loop until <paramref name="condition"/> holds, waiting for work that arrives from other threads (resolver reads, task continuations).
    /// The limit only catches a hang, so it is generous: how fast a machine delivers that work is not what a test checks.
    /// </summary>
    public void RunUntil(Func<bool> condition, int seconds = 60)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            Run();
            if (condition())
            {
                return;
            }

            if (clock.Elapsed > TimeSpan.FromSeconds(seconds))
            {
                throw new TimeoutException("The condition did not hold within " + seconds + " s.");
            }

            Thread.Sleep(1);
        }
    }

    /// <summary>Runs <paramref name="source"/> as a classic script inside a loop task, then runs the loop until it is quiet.</summary>
    public void Script(string source, string name = "test.js")
    {
        Page.Loop.QueueTask(TaskSource.DomManipulation, () => Page.RunClassicScript(source, name));
        Run();
    }

    /// <summary>Advances the clock in 1 ms steps, running the loop after each step.</summary>
    public void Tick(int milliseconds)
    {
        for (int i = 0; i < milliseconds; i++)
        {
            Clock.Advance(TimeSpan.FromMilliseconds(1));
            Run();
        }
    }
}
