using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Assets;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.OneApp;

/// <summary>
/// Serves an app's own files and its npm packages from the assembly that was built with them, and sends every other request to an inner
/// resolver (by default none: the window has no network). Nothing here reads a file or opens a socket.
/// </summary>
/// <remarks>
/// Files under <c>app/</c> are the assembly's embedded resources whose logical name is the path (<c>&lt;EmbeddedResource Include="main.js" LogicalName="app/main.js" /&gt;</c>);
/// the content type comes from the extension. The npm packages are the archive <c>RecursiveAI.OneWebRuntime.Build</c> embedded.
/// Only requests to the app's origin are served from the assembly.
/// </remarks>
public sealed class AssemblyResolver : IResourceResolver
{
    private readonly IResourceResolver _chain;
    private readonly Assembly _assembly;

    /// <summary>Creates the resolver.</summary>
    /// <param name="assembly">The assembly that holds the embedded files and, when the project declares <c>JsPackage</c> items, the npm archive.</param>
    /// <param name="origin">The origin the app is served from, such as <c>https://app.local/</c>.</param>
    /// <param name="inner">Where requests that are not for the assembly go; null denies them.</param>
    /// <exception cref="ArgumentNullException"><paramref name="assembly"/> or <paramref name="origin"/> is null.</exception>
    public AssemblyResolver(Assembly assembly, Uri origin, IResourceResolver? inner = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentNullException.ThrowIfNull(origin);
        _assembly = assembly;
        Origin = origin;
        IResourceResolver own = new OwnFiles(assembly, origin, inner ?? DenyAllResolver.Instance);
        Archive = EmbeddedAssetArchive.TryFromAssembly(assembly);
        _chain = Archive is null ? own : new EmbeddedAssetResolver(Archive, own, origin);
    }

    /// <summary>The origin the files are served from.</summary>
    public Uri Origin { get; }

    /// <summary>The npm packages the build embedded, or null when the assembly has none.</summary>
    public EmbeddedAssetArchive? Archive { get; }

    /// <summary>The import map the build wrote for the npm packages, or null when there are none.</summary>
    public string? ImportMapJson => Archive?.ImportMapJson;

    /// <summary>Reads an embedded text file, such as <c>app/stage.html</c>.</summary>
    /// <param name="name">The resource's logical name.</param>
    /// <returns>The file's text, decoded as UTF-8.</returns>
    /// <exception cref="FileNotFoundException">The assembly has no such resource.</exception>
    public string ReadText(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        using Stream stream = _assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException("The assembly has no embedded file " + name + ".");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <inheritdoc />
    public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken) => _chain.FetchAsync(request, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
        _chain.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken) =>
        _chain.ConnectWebSocketAsync(handshake, protocols, cancellationToken);

    private sealed class OwnFiles(Assembly assembly, Uri origin, IResourceResolver inner) : IResourceResolver
    {
        public ValueTask<ResourceResponse> FetchAsync(ResourceRequest request, CancellationToken cancellationToken)
        {
            Uri url = request.Url;
            if (url.IsAbsoluteUri && request.Method is "GET" or "HEAD" && string.Equals(url.Host, origin.Host, StringComparison.OrdinalIgnoreCase) && url.Port == origin.Port)
            {
                string path = url.AbsolutePath.TrimStart('/');
                if (path.StartsWith("app/", StringComparison.Ordinal))
                {
                    if (assembly.GetManifestResourceStream(path) is { } stream)
                    {
                        string type = path.EndsWith(".js", StringComparison.Ordinal) || path.EndsWith(".mjs", StringComparison.Ordinal) || path.EndsWith(".svelte", StringComparison.Ordinal) ? "text/javascript"
                            : path.EndsWith(".html", StringComparison.Ordinal) ? "text/html"
                            : path.EndsWith(".css", StringComparison.Ordinal) ? "text/css"
                            : path.EndsWith(".json", StringComparison.Ordinal) ? "application/json"
                            : "application/octet-stream";
                        return ValueTask.FromResult(new ResourceResponse(200, stream) { StatusText = "OK", FinalUrl = url, Headers = [new("Content-Type", type), new("Content-Length", stream.Length.ToString(CultureInfo.InvariantCulture))] });
                    }

                    return ValueTask.FromResult(new ResourceResponse(404) { StatusText = "Not Found", FinalUrl = url });
                }
            }

            return inner.FetchAsync(request, cancellationToken);
        }

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(Uri url, IReadOnlyList<string> protocols, string? initiatorOrigin, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(url, protocols, initiatorOrigin, cancellationToken);

        public ValueTask<IWebSocketChannel> ConnectWebSocketAsync(ResourceRequest handshake, IReadOnlyList<string> protocols, CancellationToken cancellationToken) =>
            inner.ConnectWebSocketAsync(handshake, protocols, cancellationToken);
    }
}
