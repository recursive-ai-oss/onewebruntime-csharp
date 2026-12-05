using System;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>The steps of the legacy factory functions <c>Option()</c>, <c>Image()</c> and <c>Audio()</c> (HTML §4.8.4.1, §4.10.10, §4.8.11): each makes an element in the current global object's document.</summary>
internal static class NamedConstructors
{
    /// <summary>The document the running script belongs to; the factory functions need one, as the elements they make have a node document.</summary>
    internal static Document CurrentDocument(string factory) =>
        (DomHost.Current ?? throw new InvalidOperationException(factory + " needs a current document.")).DocumentObject;
}

public partial class HTMLOptionElement
{
    /// <summary>Implements the <c>Option(text, value, defaultSelected, selected)</c> factory function; see <see cref="Create"/>.</summary>
    public static partial HTMLOptionElement NewOption(string text, string? value, bool defaultSelected, bool selected) =>
        Create(NamedConstructors.CurrentDocument("Option"), text, value, defaultSelected, selected);
}

public partial class HTMLImageElement
{
    /// <summary>Implements the <c>Image(width, height)</c> factory function: an <c>img</c> whose <c>width</c> and <c>height</c> attributes are set when given.</summary>
    public static partial HTMLImageElement NewImage(uint? width, uint? height)
    {
        var image = (HTMLImageElement)NamedConstructors.CurrentDocument("Image").CreateElement("img", null);
        if (width is { } w)
        {
            image.SetAttribute("width", w.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (height is { } h)
        {
            image.SetAttribute("height", h.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return image;
    }
}

public partial class HTMLAudioElement
{
    /// <summary>Implements the <c>Audio(src)</c> factory function: an <c>audio</c> with <c>preload="auto"</c> and, when given, its <c>src</c>.</summary>
    public static partial HTMLAudioElement NewAudio(string? src)
    {
        var audio = (HTMLAudioElement)NamedConstructors.CurrentDocument("Audio").CreateElement("audio", null);
        audio.SetAttribute("preload", "auto");
        if (src is not null)
        {
            audio.SetAttribute("src", src);
        }

        return audio;
    }
}
