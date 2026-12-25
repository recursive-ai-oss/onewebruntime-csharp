using System;
using System.Collections.Generic;
using System.Globalization;
using OneHtml = RecursiveAI.OneHtml;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// The image source a layout page reads when its document runs scripts: the store's images, with the image each <c>img</c> element chose by its
/// <c>srcset</c>, <c>sizes</c> and <c>&lt;picture&gt;</c> (HTML §4.8.4.3) answered through <see cref="IImageSource.TryGetElementSource"/>.
/// </summary>
/// <remarks>
/// OneRender looks images up by address, so the density of the chosen candidate travels in the address (<c>url</c>, a separator, the density) and
/// is divided out of the natural size here (HTML §4.8.4.3 "density-corrected natural width"). Event-loop thread only.
/// </remarks>
internal sealed class ElementImageSource(IImageSource inner, ImageStore store, OneRenderImageDecoder choices, MutableDocument document, AddressPool addresses) : IImageSource, IResourceResolver
{
    internal const char Separator = '\u0001';

    // A chosen address with its density written after it, made once.
    private readonly Dictionary<(string Url, double Density), string> _dense = [];

    /// <summary>The mutable node behind a node the page shows, or null when the page cannot say (it is still being made).</summary>
    public Func<OneHtml.Node, MutableNode?>? PageNodes { get; set; }

    public bool TryGetElementSource(OneHtml.Node element, out string address)
    {
        address = string.Empty;
        try
        {
            // A page behind the document asks about a node of the version it shows, which only the page can still name.
            MutableNode image;
            if (PageNodes?.Invoke(element) is { } shown)
            {
                image = shown;
            }
            else
            {
                WorkingSnapshot snapshot = document.Snapshot();
                if (!ReferenceEquals(snapshot.Document, element.Document))
                {
                    return false;
                }

                image = snapshot.ToMutable(element);
            }

            if (!choices.TryGetChoice(image, out string url, out double density))
            {
                if (!ChoosesAmongSources(image) && !IsLazy(image))
                {
                    return false;
                }

                // Nothing is chosen yet: src may not be the source at all, or the image is lazy and it is the image loader that says when
                // to fetch it. A script that forces layout gets here before the loader has seen the element.
                address = Separator.ToString();
                return true;
            }

            address = density == 1 ? url : WithDensity(url, density);
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // edits are pending: the page asks again after the next flush
        }
    }

    private string WithDensity(string url, double density)
    {
        if (!_dense.TryGetValue((url, density), out string? made))
        {
            if (_dense.Count >= 1024)
            {
                _dense.Clear();
            }

            _dense.Add((url, density), made = url + Separator + density.ToString("R", CultureInfo.InvariantCulture));
        }

        return made;
    }

    // HTML §4.8.4.3: with a srcset, or inside a picture, the source is what selection picks, and only the image loader makes that pick.
    private static bool ChoosesAmongSources(MutableNode img) =>
        img.GetAttribute("srcset") is not null || (img.Parent is { IsNull: false } parent && parent.Kind == NodeKind.Element && parent.LocalName == "picture");

    private static bool IsLazy(MutableNode img) => string.Equals(img.GetAttribute("loading"), "lazy", System.StringComparison.OrdinalIgnoreCase);

    public bool TryGetCanvas(OneHtml.Node element, out ImageInfo image) => inner.TryGetCanvas(element, out image);

    public bool AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs) => inner.AdvanceAnimatedImages(nowMs, paused, out nextMs);

    public void NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView) => inner.NoteImageVisibility(drawn, inView);

    public bool TryGetImage(string address, out ImageInfo image) => TryGetImage(address, false, out image);

    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
    {
        (string url, double density) = Split(address);
        if (url.Length == 0)
        {
            image = default; // a lazy image not fetched: nothing to ask the host for
            return false;
        }

        if (!inner.TryGetImage(url, storedOrientation, out image))
        {
            return false;
        }

        if (density != 1)
        {
            image = image with { Width = image.Width / density, Height = image.Height / density };
        }

        return true;
    }

    public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
    {
        (string url, double density) = Split(addresses.Get(source));
        if (url.Length == 0)
        {
            (width, height) = (0, 0);
            return false;
        }

        if (!store.TryGetNaturalSize(kind, url, out width, out height))
        {
            return false;
        }

        if (density != 1 && kind == ReplacedKind.Image)
        {
            width /= density;
            height /= density;
        }

        return true;
    }

    // A background or other style image may be a vector picture with a ratio and no size.
    public bool TryGetImageRatio(string address, out double ratio)
    {
        ratio = 0;
        string url = Split(address).Url;
        return url.Length > 0 && inner.TryGetImageRatio(url, out ratio);
    }

    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha) =>
        ((OneRender.Tree.IResourceResolver)store).TryGetImageAlpha(address, out width, out height, out alpha);

    public bool TryGetSvg(string address, out string? svg) => ((OneRender.Tree.IResourceResolver)store).TryGetSvg(address, out svg);

    public bool TryGetDocument(string address, out string? html) => store.TryGetDocument(address, out html);

    public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio) =>
        store.TryGetNaturalRatio(kind, Split(addresses.Get(source)).Url, out ratio);

    private (string Url, double Density) Split(string address)
    {
        int cut = address.IndexOf(Separator, StringComparison.Ordinal);
        if (cut < 0)
        {
            return (address, 1);
        }

        return double.TryParse(address.AsSpan(cut + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 && double.IsFinite(d)
            ? (addresses.Get(address.AsSpan(0, cut)), d)
            : (addresses.Get(address.AsSpan(0, cut)), 1);
    }
}
