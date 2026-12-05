using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Host;

/// <summary>One name and value of a form's entry list (HTML §4.10.21.4 "constructing the entry list"); file entries arrive with the File API.</summary>
/// <param name="Name">The entry name.</param>
/// <param name="Value">The entry value with newlines normalized as the specification says.</param>
public sealed record FormEntry(string Name, string Value);

/// <summary>A form submission the host is asked to carry out: navigation and the network are the host's, so the library stops here.</summary>
/// <param name="Form">The form.</param>
/// <param name="Submitter">The submit button that caused it, or null.</param>
/// <param name="Method"><c>get</c>, <c>post</c> or <c>dialog</c>.</param>
/// <param name="Action">The form's action resolved against the document base URL.</param>
/// <param name="Enctype">One of the three form encoding types.</param>
/// <param name="Target">The target browsing context name.</param>
/// <param name="Entries">The entry list, in tree order.</param>
public sealed record FormSubmission(HTMLFormElement Form, HTMLElement? Submitter, string Method, string Action, string Enctype, string Target, IReadOnlyList<FormEntry> Entries);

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

internal sealed class NoImages : IImageSource
{
    public static readonly NoImages Instance = new();

    public ImageState Query(HTMLImageElement image) => new(Complete: image.GetAttribute("src") is null && image.GetAttribute("srcset") is null, 0, 0, string.Empty);

    public Task Decode(HTMLImageElement image, CancellationToken cancellationToken) =>
        Task.FromException(new WebDomException("The source image cannot be decoded.", "EncodingError"));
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
