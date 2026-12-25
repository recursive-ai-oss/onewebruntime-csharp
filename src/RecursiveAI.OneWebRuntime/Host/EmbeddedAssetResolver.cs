using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Assets;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// A resolver that serves the files <c>RecursiveAI.OneWebRuntime.Build</c> embedded (the npm packages under <c>/_npm/</c>) from an
/// <see cref="EmbeddedAssetArchive"/>, and forwards every other request to an inner resolver. It is what lets an app that asked for
/// <c>&lt;JsPackage Include="lit" /&gt;</c> run <c>import "lit"</c> through the generated import map with no network.
/// </summary>
/// <remarks>
/// Only <c>GET</c> and <c>HEAD</c> are served from the archive. When <see cref="Origin"/> is set, only URLs on that origin are, so a
/// request to another site that happens to use the same path still goes to the inner resolver. A path under the archive's base path that
/// is not in the archive answers 404 and is never forwarded.
/// </remarks>
public sealed class EmbeddedAssetResolver : IResourceResolver
{
    private readonly EmbeddedAssetArchive _archive;
    private readonly IResourceResolver _inner;

    /// <summary>Creates the resolver.</summary>
    /// <param name="archive">The embedded files.</param>
    /// <param name="inner">Where everything else goes; <see cref="DenyAllResolver.Instance"/> when null.</param>
    /// <param name="origin">The origin that serves the archive (scheme, host and port), or null to serve any URL with a matching path.</param>
    public EmbeddedAssetResolver(EmbeddedAssetArchive archive, IResourceResolver? inner = null, Uri? origin = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        _archive = archive;
        _inner = inner ?? DenyAllResolver.Instance;
        Origin = origin;
    }

    /// <summary>The origin that serves the archive, or null for any.</summary>
    public Uri? Origin { get; }

    /// <inheritdoc />
    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Uri url = request.Url;
        bool method = request.Method is "GET" or "HEAD";
        if (method && url.IsAbsoluteUri && url.AbsolutePath.StartsWith(_archive.BasePath, StringComparison.Ordinal) && OnOrigin(url))
        {
            if (_archive.TryGet(url, out EmbeddedAsset asset))
            {
                var response = new ResourceResponse(200, new MemoryStream(asset.Content.ToArray(), writable: false))
                {
                    StatusText = "OK",
                    FinalUrl = url,
                    Headers = [new("Content-Type", asset.ContentType), new("Content-Length", asset.Content.Length.ToString(CultureInfo.InvariantCulture))],
                };
                return ValueTask.FromResult(response);
            }
            return ValueTask.FromResult(new ResourceResponse(404) { StatusText = "Not Found", FinalUrl = url });
        }
        return _inner.FetchAsync(request, cancellationToken);
    }

    private bool OnOrigin(Uri url) =>
        Origin is null || (string.Equals(url.Scheme, Origin.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(url.Host, Origin.Host, StringComparison.OrdinalIgnoreCase)
            && url.Port == Origin.Port);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        _inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken) =>
        _inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);
}
