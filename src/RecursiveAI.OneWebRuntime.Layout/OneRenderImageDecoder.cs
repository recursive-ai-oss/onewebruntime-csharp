using System;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Host;

namespace RecursiveAI.OneWebRuntime.Layout;

/// <summary>
/// Decodes the images <c>img</c> elements fetch, through the same <see cref="ImageStore"/> OneRender paints from, so what a page reports
/// (<c>naturalWidth</c>, <c>load</c>, <c>error</c>) and what it draws come from one decode. Set it as <see cref="WebHost.ImageDecoder"/>.
/// </summary>
/// <remarks>
/// The store reads the bytes of an address through its own lookup, so that lookup must be able to produce what the resolver served for the
/// request: a host that fetches in the lookup (as the headless page does) or one that caches what it fetched. Event-loop thread only.
/// </remarks>
public sealed class OneRenderImageDecoder : IImageDecoder, IImageElementSink
{
    private readonly ImageStore _store;
    private readonly Dictionary<ulong, (string Address, double Density)> _chosen = [];

    /// <summary>Creates a decoder over <paramref name="store"/>.</summary>
    /// <param name="store">The store the layout factory paints from (<see cref="OneRenderLayoutFactory.Images"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="store"/> is null.</exception>
    public OneRenderImageDecoder(ImageStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <inheritdoc/>
    public bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image)
    {
        image = default;
        if (bytes.IsEmpty || !_store.TryGetImage(url.AbsoluteUri, out ImageInfo info))
        {
            return false;
        }

        image = new DecodedImage(Dimension(info.Width), Dimension(info.Height));
        return true;
    }

    private static uint Dimension(double v) => v > 0 && v < uint.MaxValue ? (uint)Math.Round(v, MidpointRounding.AwayFromZero) : 0;

    /// <summary>Raised when an element's chosen image changed, so a layout made with this decoder lays the document out again (see <see cref="OneRenderLayoutFactory.ImageDecoder"/>).</summary>
    internal event Action? ChoicesChanged;

    /// <inheritdoc/>
    void IImageElementSink.ImageChanged(MutableNode element, string? address, double density)
    {
        if (address is null)
        {
            if (!_chosen.Remove(element.Key))
            {
                return;
            }
        }
        else if (_chosen.TryGetValue(element.Key, out (string Address, double Density) old) && old == (address, density))
        {
            return;
        }
        else
        {
            _chosen[element.Key] = (address, density);
        }

        ChoicesChanged?.Invoke();
    }

    internal bool TryGetChoice(MutableNode element, out string address, out double density)
    {
        bool found = _chosen.TryGetValue(element.Key, out (string Address, double Density) c);
        (address, density) = found ? c : (string.Empty, 1);
        return found;
    }
}
