using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Oracle.Chrome;

/// <summary>A loopback HTTP server over an <see cref="IResourceResolver"/>, for the Chrome side only. Our engine reads the same resolver directly.</summary>
public sealed class FixtureServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    /// <summary>Starts serving <paramref name="resolver"/> on a free loopback port.</summary>
    public FixtureServer(IResourceResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _loop = Task.Run(() => Loop(resolver));
    }

    /// <summary>The port.</summary>
    public int Port { get; }

    internal static int FreePort()
    {
        TcpListener l = new(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    private async Task Loop(IResourceResolver resolver)
    {
        while (!_stop.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(async () =>
            {
                try
                {
                    ResourceResponse? r = await resolver.ResolveAsync(ctx.Request.RawUrl ?? "/", _stop.Token).ConfigureAwait(false);
                    ctx.Response.StatusCode = r?.Status ?? 404;
                    ctx.Response.Headers["Cache-Control"] = "no-store";
                    if (r is not null)
                    {
                        ctx.Response.ContentType = r.ContentType;
                        ctx.Response.ContentLength64 = r.Body.Length;
                        await ctx.Response.OutputStream.WriteAsync(r.Body, _stop.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is HttpListenerException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
                finally { ctx.Response.Close(); }
            });
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener.Close();
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }
}
