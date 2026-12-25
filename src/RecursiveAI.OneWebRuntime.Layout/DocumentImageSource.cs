using System;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Layout;

// The host's images as one document names them. All documents of a page share the images, so who asks is settled here: a picture the
// document's policy refuses is not shown to it, and while the host reads one ScriptingContext.Current is the document asking. A frame's
// relative addresses are resolved against its own base first.
internal sealed class DocumentImageSource(IImageSource images, IResourceResolver resources, Uri? frameBase, ScriptingContext? owner, AddressPool addresses)
    : IImageSource, IResourceResolver
{
    private string Resolve(string address)
    {
        if (frameBase is null)
        {
            return address;
        }

        // A chosen source carries its density after a separator, which is not part of the address.
        int cut = address.IndexOf(ElementImageSource.Separator, StringComparison.Ordinal);
        string url = cut < 0 ? address : addresses.Get(address.AsSpan(0, cut));
        return !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(frameBase, url, out Uri? absolute)
            ? string.Concat(absolute.AbsoluteUri, address.AsSpan(url.Length))
            : address;
    }

    // Null when the document may not have the picture.
    private string? Allowed(string address)
    {
        address = Resolve(address);
        int cut = address.IndexOf(ElementImageSource.Separator, StringComparison.Ordinal);
        return owner is null || cut == 0 || owner.RendererMayShow(cut < 0 ? address : addresses.Get(address.AsSpan(0, cut))) ? address : null;
    }

    public bool TryGetElementSource(Node element, out string address) => images.TryGetElementSource(element, out address);

    public bool TryGetImage(string address, out ImageInfo image) => TryGetImage(address, false, out image);

    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
    {
        image = default;
        if (Allowed(address) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return images.TryGetImage(allowed, storedOrientation, out image);
    }

    public bool TryGetImageRatio(string address, out double ratio)
    {
        ratio = 0;
        if (Allowed(address) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return images.TryGetImageRatio(allowed, out ratio);
    }

    public bool TryGetCanvas(Node element, out ImageInfo image) => images.TryGetCanvas(element, out image);

    public bool AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs) => images.AdvanceAnimatedImages(nowMs, paused, out nextMs);

    public void NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView) => images.NoteImageVisibility(drawn, inView);

    public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
    {
        width = height = 0;
        if (Allowed(addresses.Get(source)) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return resources.TryGetNaturalSize(kind, allowed, out width, out height);
    }

    public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio)
    {
        ratio = 0;
        if (Allowed(addresses.Get(source)) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return resources.TryGetNaturalRatio(kind, allowed, out ratio);
    }

    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
    {
        width = height = 0;
        alpha = default;
        if (Allowed(addresses.Get(address)) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return resources.TryGetImageAlpha(allowed, out width, out height, out alpha);
    }

    public bool TryGetSvg(string address, out string? svg)
    {
        svg = null;
        if (Allowed(address) is not { } allowed)
        {
            return false;
        }

        using IDisposable? current = owner?.MakeCurrent();
        return resources.TryGetSvg(allowed, out svg);
    }
}
