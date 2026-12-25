using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Headless.Tests;

/// <summary>Serves strings by path; a path can be held until the test releases it.</summary>
internal sealed class MapResolver : IResourceResolver
{
    private readonly Dictionary<string, (string Body, string Type)> _files = [];
    private readonly Dictionary<string, TaskCompletionSource> _gates = [];

    public MapResolver Add(string path, string body, string type = "text/html")
    {
        _files[path] = (body, type);
        return this;
    }

    private readonly Dictionary<string, KeyValuePair<string, string>> _headers = [];

    public MapResolver AddHeader(string path, string name, string value)
    {
        _headers[path] = new(name, value);
        return this;
    }

    private readonly Dictionary<string, (byte[] Body, string Type)> _binary = [];

    public MapResolver AddBytes(string path, byte[] body, string type)
    {
        _binary[path] = (body, type);
        return this;
    }

    /// <summary>The paths asked for, in order.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

    public TaskCompletionSource Hold(string path)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _gates[path] = tcs;
        return tcs;
    }

    public async ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        string path = request.Url.PathAndQuery;
        Requests.Enqueue(path);
        if (_gates.TryGetValue(path, out TaskCompletionSource? gate))
        {
            await gate.Task.ConfigureAwait(false);
        }
        if (_binary.TryGetValue(path, out var bin))
        {
            return new ResourceResponse(200, new MemoryStream(bin.Body)) { FinalUrl = request.Url, Headers = [new KeyValuePair<string, string>("Content-Type", bin.Type)] };
        }
        if (!_files.TryGetValue(path, out var file))
        {
            return new ResourceResponse(404) { FinalUrl = request.Url };
        }
        return new ResourceResponse(200, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(file.Body)))
        {
            FinalUrl = request.Url,
            Headers = _headers.TryGetValue(path, out var extra)
                ? [new KeyValuePair<string, string>("Content-Type", file.Type), extra]
                : [new KeyValuePair<string, string>("Content-Type", file.Type)],
        };
    }

    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        throw new ResourceResolverException("no sockets");
}

internal static class Pages
{
    public static readonly Uri Root = new("https://headless.test/");

    public static HeadlessPage Open(MapResolver files, string html, Action<HeadlessPage>? before = null, long stepBudget = 200_000)
    {
        files.Add("/index.html", html);
        return HeadlessPage.Load(new Uri(Root, "index.html"), new HeadlessOptions { Resolver = files, StepBudget = stepBudget, BeforeScripts = before });
    }

    public static HeadlessPage Open(string html, long stepBudget = 200_000, Action<HeadlessPage>? before = null) => Open(new MapResolver(), html, before, stepBudget);
}

internal sealed class Listener(Action<RecursiveAI.OneWebRuntime.Dom.Event> handler) : RecursiveAI.OneWebRuntime.Dom.EventListener
{
    public void HandleEvent(RecursiveAI.OneWebRuntime.Dom.Event e) => handler(e);
}
