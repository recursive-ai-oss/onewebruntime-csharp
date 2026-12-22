using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>A form submission the host is asked to carry out: navigation and the network are the host's, so the library stops here.</summary>
/// <param name="Form">The form.</param>
/// <param name="Submitter">The submit button that caused it, or null.</param>
/// <param name="Method"><c>get</c>, <c>post</c> or <c>dialog</c>.</param>
/// <param name="Action">The form's action resolved against the document base URL.</param>
/// <param name="Enctype">One of the three form encoding types.</param>
/// <param name="Target">The target browsing context name.</param>
/// <param name="Entries">The entry list (HTML §4.10.21.4) after the <c>formdata</c> listeners ran: string and file entries in tree order, newlines normalized.</param>
public sealed record FormSubmission(HTMLFormElement Form, HTMLElement? Submitter, string Method, string Action, string Enctype, string Target, IReadOnlyList<KeyValuePair<string, Union<Files.File, string>>> Entries);

/// <summary>The host's side of form submission. Called on the event-loop thread after the <c>submit</c> and <c>formdata</c> events ran and neither was canceled.</summary>
public interface IFormSubmissionHandler
{
    /// <summary>Carries out the submission.</summary>
    /// <param name="submission">What to submit.</param>
    void Submit(FormSubmission submission);
}

internal sealed class NoFormSubmission : IFormSubmissionHandler
{
    public static readonly NoFormSubmission Instance = new();

    public void Submit(FormSubmission submission)
    {
    }
}

/// <summary>What an <c>img</c> element's image looks like to script (HTML §4.8.3).</summary>
/// <param name="Complete">Whether the image is fully loaded and decoded, or there is nothing to load.</param>
/// <param name="NaturalWidth">Density-corrected width in CSS pixels, 0 when unavailable.</param>
/// <param name="NaturalHeight">Density-corrected height in CSS pixels, 0 when unavailable.</param>
/// <param name="CurrentSrc">The selected source URL, empty when none.</param>
public readonly record struct ImageState(bool Complete, uint NaturalWidth, uint NaturalHeight, string CurrentSrc);

/// <summary>The load and pixel pipeline for images. The default reports nothing loaded.</summary>
public interface IImageSource
{
    /// <summary>The current state of the image of <paramref name="image"/>.</summary>
    ImageState Query(HTMLImageElement image);

    /// <summary>Decodes the image of <paramref name="image"/> (<c>HTMLImageElement.decode()</c>); throws when it cannot.</summary>
    Task Decode(HTMLImageElement image, CancellationToken cancellationToken);
}

/// <summary>
/// Implemented by an <see cref="IImageDecoder"/> that also needs to know which image each <c>img</c> element shows, such as the layout, which sizes and
/// paints the element from the chosen candidate of its <c>srcset</c> or <c>picture</c> instead of its <c>src</c>.
/// </summary>
/// <remarks>Called on the event-loop thread, when an element's current request changes, becomes available or broken, or its density changes.</remarks>
public interface IImageElementSink
{
    /// <summary>The current image of <paramref name="element"/> changed.</summary>
    /// <param name="element">The <c>img</c> element.</param>
    /// <param name="address">The absolute URL of the available image, empty while it is still to come (lazy and not yet near the viewport, or loading), or null when the element shows none (broken, or nothing to load).</param>
    /// <param name="density">The pixel density of the chosen candidate (1 for <c>1x</c>, <c>src</c> and <c>w</c> candidates resolved to a density); the natural size is the decoded size divided by it.</param>
    void ImageChanged(RecursiveAI.OneHtml.Mutation.MutableNode element, string? address, double density);
}

/// <summary>What a decoder reports about an image it accepted.</summary>
/// <param name="Width">The intrinsic width in CSS pixels, 0 when the image has none (an SVG with no width).</param>
/// <param name="Height">The intrinsic height in CSS pixels, 0 when the image has none.</param>
public readonly record struct DecodedImage(uint Width, uint Height);

/// <summary>
/// Decodes fetched image bytes. The engine fetches an <c>img</c> element's resource through <see cref="WebHost.Resolver"/> and hands the bytes
/// here; whether they are a decodable image decides between the <c>load</c> and <c>error</c> events (HTML §4.8.4.3, "update the image data").
/// A host without a decoder keeps the behaviour of <see cref="IImageSource"/>: no image is ever loaded.
/// </summary>
/// <remarks>Called on the event-loop thread, once per fetched resource. Implementations should reject, not throw, on malformed input.</remarks>
public interface IImageDecoder
{
    /// <summary>Decodes an image.</summary>
    /// <param name="url">The final URL the bytes came from.</param>
    /// <param name="bytes">The response body, at most 64 MiB.</param>
    /// <param name="image">Its intrinsic size.</param>
    /// <returns>False when the bytes are not an image the decoder supports.</returns>
    bool TryDecode(Uri url, ReadOnlyMemory<byte> bytes, out DecodedImage image);
}

internal sealed class NoImages : IImageSource
{
    public static readonly NoImages Instance = new();

    public ImageState Query(HTMLImageElement image) => new(Complete: image.GetAttribute("src") is null && image.GetAttribute("srcset") is null, 0, 0, string.Empty);

    public Task Decode(HTMLImageElement image, CancellationToken cancellationToken) =>
        Task.FromException(new DomException("The source image cannot be decoded.", "EncodingError"));
}

/// <summary>
/// What the page and renderer around a document answer or do: the facts script reads that need rendering (focusability, text with
/// layout), where real focus goes, visibility and the referrer.
/// </summary>
public interface IPageHost
{
    /// <summary>Whether the document is visible (<c>document.visibilityState</c>).</summary>
    DocumentVisibilityState Visibility { get; }

    /// <summary>The referrer of the document (<c>document.referrer</c>).</summary>
    string Referrer { get; }

    /// <summary>Whether the document has system focus (<c>document.hasFocus()</c>).</summary>
    bool HasSystemFocus { get; }

    /// <summary>
    /// Whether rendering lets <paramref name="element"/> take focus (HTML §6.6.2: being rendered, not <c>visibility: hidden</c>). The default
    /// is true: without a page everything focusable by markup is rendered.
    /// </summary>
    bool IsBeingRendered(Element element);

    /// <summary>Focus moved to <paramref name="element"/> (null: to the viewport). The host moves real focus and scrolls it into view unless told not to.</summary>
    void FocusChanged(Element? element, bool preventScroll, bool focusVisible);

    /// <summary>The rendered text of <paramref name="element"/> for <c>innerText</c> (HTML §3.2.7); null makes the library use the text-content fallback.</summary>
    string? RenderedText(Element element);
}

internal sealed class DefaultPageHost : IPageHost
{
    public static readonly DefaultPageHost Instance = new();

    public DocumentVisibilityState Visibility => DocumentVisibilityState.Visible;

    public string Referrer => string.Empty;

    public bool HasSystemFocus => true;

    public bool IsBeingRendered(Element element) => true;

    public void FocusChanged(Element? element, bool preventScroll, bool focusVisible)
    {
    }

    public string? RenderedText(Element element) => null;
}
