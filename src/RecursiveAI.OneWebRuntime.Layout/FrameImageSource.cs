using System;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace RecursiveAI.OneWebRuntime.Layout;

// The host's images as a frame's document names them: a relative address is resolved against the frame's own base first.
internal sealed class FrameImageSource(IImageSource images, IResourceResolver resources, Uri baseUrl) : IImageSource, IResourceResolver
{
    private string Resolve(string address) =>
        !address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(baseUrl, address, out Uri? absolute) ? absolute.AbsoluteUri : address;

    public bool TryGetImage(string address, out ImageInfo image) => images.TryGetImage(Resolve(address), out image);

    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image) => images.TryGetImage(Resolve(address), storedOrientation, out image);

    public bool TryGetImageRatio(string address, out double ratio) => images.TryGetImageRatio(Resolve(address), out ratio);

    public bool TryGetCanvas(Node element, out ImageInfo image) => images.TryGetCanvas(element, out image);

    public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height) =>
        resources.TryGetNaturalSize(kind, Resolve(source.ToString()), out width, out height);

    public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio) => resources.TryGetNaturalRatio(kind, Resolve(source.ToString()), out ratio);

    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha) =>
        resources.TryGetImageAlpha(Resolve(address.ToString()), out width, out height, out alpha);

    public bool TryGetSvg(string address, out string? svg) => resources.TryGetSvg(Resolve(address), out svg);
}
