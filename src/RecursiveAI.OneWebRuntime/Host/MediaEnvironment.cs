using System;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>
/// The host's description of the display and the user's preferences, as media queries see them: viewport size, device pixel ratio, colour
/// scheme, reduced motion, pointer capabilities and the like (Media Queries 5 §4 to §7). The host assigns <see cref="Features"/> when
/// anything changes; each document re-evaluates its <c>matchMedia</c> lists at its next rendering update (HTML §8.1.7.3 "evaluate media
/// queries and report changes") and restyles with the new values.
/// </summary>
/// <remarks>Threading: set <see cref="Features"/> on the event-loop thread.</remarks>
public sealed class MediaEnvironment
{
    private RecursiveAI.OneHtml.Css.MediaFeatures _features = RecursiveAI.OneHtml.Css.MediaFeatures.Default;

    /// <summary>The current values; the default is a 1280×720 px screen at one device pixel per CSS pixel, light scheme, no preferences, with a fine hovering pointer.</summary>
    public RecursiveAI.OneHtml.Css.MediaFeatures Features
    {
        get => _features;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!_features.Equals(value))
            {
                _features = value;
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Raised after <see cref="Features"/> changed to a different value, on the thread that changed it.</summary>
    public event Action? Changed;

    // A frame's environment: the page's features as they change, with the frame's own size. The page does not keep the frame's alive.
    internal MediaEnvironment Follow()
    {
        var frame = new MediaEnvironment { Features = _features };
        var weak = new WeakReference<MediaEnvironment>(frame);
        Action? follow = null;
        follow = () =>
        {
            if (weak.TryGetTarget(out MediaEnvironment? child))
            {
                child.Features = Features with { Width = child.Features.Width, Height = child.Features.Height };
            }
            else
            {
                Changed -= follow;
            }
        };
        Changed += follow;
        return frame;
    }
}

/// <summary>
/// Answers the layout-dependent half of <c>getComputedStyle</c> (CSSOM §9 "resolved value"): for <c>width</c>, <c>height</c>, margins,
/// paddings and insets the resolved value is the used value, which only layout knows. Without a provider the computed value is returned.
/// </summary>
public interface IResolvedStyleProvider
{
    /// <summary>The resolved value of a layout-dependent property, or null to fall back to the computed value.</summary>
    /// <param name="element">The element (an <c>Element</c> of the document).</param>
    /// <param name="pseudoElement">The pseudo-element selector as given to <c>getComputedStyle</c>, or null.</param>
    /// <param name="property">The lower-case property name.</param>
    string? GetResolvedValue(RecursiveAI.OneWebRuntime.Dom.Element element, string? pseudoElement, string property);
}
