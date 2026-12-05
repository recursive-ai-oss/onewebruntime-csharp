// Factories for the generated HTML element classes: each class gets an internal creation path, and the table maps local names to them.
using System;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Dom;

internal static class ElementFactory
{
    /// <summary>The object for an element: the generated class of its local name in the HTML namespace (HTMLUnknownElement for unknown names without a hyphen), or Element for other namespaces.</summary>
    public static Element Create(MutableNode n)
    {
        if (n.Namespace == ElementNamespace.Svg)
        {
            return Svg.SvgFactory.Create(n);
        }
        if (n.Namespace != ElementNamespace.Html)
        {
            return Element.NewElement();
        }
        return n.LocalName switch
        {
            "a" => Html.HTMLAnchorElement.NewHTMLAnchorElement(),
            "area" => Html.HTMLAreaElement.NewHTMLAreaElement(),
            "audio" => Html.HTMLAudioElement.NewHTMLAudioElement(),
            "base" => Html.HTMLBaseElement.NewHTMLBaseElement(),
            "blockquote" => Html.HTMLQuoteElement.NewHTMLQuoteElement(),
            "body" => Html.HTMLBodyElement.NewHTMLBodyElement(),
            "br" => Html.HTMLBRElement.NewHTMLBRElement(),
            "button" => Html.HTMLButtonElement.NewHTMLButtonElement(),
            "canvas" => Html.HTMLCanvasElement.NewHTMLCanvasElement(),
            "caption" => Html.HTMLTableCaptionElement.NewHTMLTableCaptionElement(),
            "col" => Html.HTMLTableColElement.NewHTMLTableColElement(),
            "colgroup" => Html.HTMLTableColElement.NewHTMLTableColElement(),
            "data" => Html.HTMLDataElement.NewHTMLDataElement(),
            "datalist" => Html.HTMLDataListElement.NewHTMLDataListElement(),
            "del" => Html.HTMLModElement.NewHTMLModElement(),
            "details" => Html.HTMLDetailsElement.NewHTMLDetailsElement(),
            "dialog" => Html.HTMLDialogElement.NewHTMLDialogElement(),
            "dir" => Html.HTMLDirectoryElement.NewHTMLDirectoryElement(),
            "div" => Html.HTMLDivElement.NewHTMLDivElement(),
            "dl" => Html.HTMLDListElement.NewHTMLDListElement(),
            "embed" => Html.HTMLEmbedElement.NewHTMLEmbedElement(),
            "fieldset" => Html.HTMLFieldSetElement.NewHTMLFieldSetElement(),
            "font" => Html.HTMLFontElement.NewHTMLFontElement(),
            "form" => Html.HTMLFormElement.NewHTMLFormElement(),
            "frame" => Html.HTMLFrameElement.NewHTMLFrameElement(),
            "frameset" => Html.HTMLFrameSetElement.NewHTMLFrameSetElement(),
            "h1" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "h2" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "h3" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "h4" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "h5" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "h6" => Html.HTMLHeadingElement.NewHTMLHeadingElement(),
            "head" => Html.HTMLHeadElement.NewHTMLHeadElement(),
            "hr" => Html.HTMLHRElement.NewHTMLHRElement(),
            "html" => Html.HTMLHtmlElement.NewHTMLHtmlElement(),
            "iframe" => Html.HTMLIFrameElement.NewHTMLIFrameElement(),
            "img" => Html.HTMLImageElement.NewHTMLImageElement(),
            "input" => Html.HTMLInputElement.NewHTMLInputElement(),
            "ins" => Html.HTMLModElement.NewHTMLModElement(),
            "label" => Html.HTMLLabelElement.NewHTMLLabelElement(),
            "legend" => Html.HTMLLegendElement.NewHTMLLegendElement(),
            "li" => Html.HTMLLIElement.NewHTMLLIElement(),
            "link" => Html.HTMLLinkElement.NewHTMLLinkElement(),
            "map" => Html.HTMLMapElement.NewHTMLMapElement(),
            "marquee" => Html.HTMLMarqueeElement.NewHTMLMarqueeElement(),
            "menu" => Html.HTMLMenuElement.NewHTMLMenuElement(),
            "meta" => Html.HTMLMetaElement.NewHTMLMetaElement(),
            "meter" => Html.HTMLMeterElement.NewHTMLMeterElement(),
            "object" => Html.HTMLObjectElement.NewHTMLObjectElement(),
            "ol" => Html.HTMLOListElement.NewHTMLOListElement(),
            "optgroup" => Html.HTMLOptGroupElement.NewHTMLOptGroupElement(),
            "option" => Html.HTMLOptionElement.NewHTMLOptionElement(),
            "output" => Html.HTMLOutputElement.NewHTMLOutputElement(),
            "p" => Html.HTMLParagraphElement.NewHTMLParagraphElement(),
            "param" => Html.HTMLParamElement.NewHTMLParamElement(),
            "picture" => Html.HTMLPictureElement.NewHTMLPictureElement(),
            "pre" => Html.HTMLPreElement.NewHTMLPreElement(),
            "progress" => Html.HTMLProgressElement.NewHTMLProgressElement(),
            "q" => Html.HTMLQuoteElement.NewHTMLQuoteElement(),
            "script" => Html.HTMLScriptElement.NewHTMLScriptElement(),
            "select" => Html.HTMLSelectElement.NewHTMLSelectElement(),
            "slot" => Html.HTMLSlotElement.NewHTMLSlotElement(),
            "source" => Html.HTMLSourceElement.NewHTMLSourceElement(),
            "span" => Html.HTMLSpanElement.NewHTMLSpanElement(),
            "style" => Html.HTMLStyleElement.NewHTMLStyleElement(),
            "table" => Html.HTMLTableElement.NewHTMLTableElement(),
            "tbody" => Html.HTMLTableSectionElement.NewHTMLTableSectionElement(),
            "td" => Html.HTMLTableCellElement.NewHTMLTableCellElement(),
            "template" => Html.HTMLTemplateElement.NewHTMLTemplateElement(),
            "textarea" => Html.HTMLTextAreaElement.NewHTMLTextAreaElement(),
            "tfoot" => Html.HTMLTableSectionElement.NewHTMLTableSectionElement(),
            "th" => Html.HTMLTableCellElement.NewHTMLTableCellElement(),
            "thead" => Html.HTMLTableSectionElement.NewHTMLTableSectionElement(),
            "time" => Html.HTMLTimeElement.NewHTMLTimeElement(),
            "title" => Html.HTMLTitleElement.NewHTMLTitleElement(),
            "tr" => Html.HTMLTableRowElement.NewHTMLTableRowElement(),
            "track" => Html.HTMLTrackElement.NewHTMLTrackElement(),
            "ul" => Html.HTMLUListElement.NewHTMLUListElement(),
            "video" => Html.HTMLVideoElement.NewHTMLVideoElement(),
            // HTML §4.13.5: an element whose custom element creation failed ("failed" state) is an HTMLUnknownElement; otherwise a generated typed
            // class for this name when the app has one (the object is an HTMLElement either way).
            _ when n.LocalName.Contains('-', StringComparison.Ordinal) => IsFailedCustomElement(n)
                ? Html.HTMLUnknownElement.NewHTMLUnknownElement()
                : Proxies.JsElementRegistry.TryCreate(n.LocalName, out Html.HTMLElement typed) ? typed : Html.HTMLElement.NewHTMLElement(),
            _ when KnownHtml.Contains(n.LocalName) => Html.HTMLElement.NewHTMLElement(),
            _ => Html.HTMLUnknownElement.NewHTMLUnknownElement(),
        };
    }

    private static bool IsFailedCustomElement(MutableNode n) =>
        n.Document?.CustomElements is { } registry && registry.GetState(n) == CustomElementState.Failed;

    internal static readonly System.Collections.Generic.HashSet<string> KnownHtml = new(StringComparer.Ordinal)
    {
        "abbr", "acronym", "address", "article", "aside", "b", "bdi", "bdo", "big", "center", "cite", "code", "dd", "dfn", "dt", "em", "figcaption", "figure", "footer", "header", "hgroup", "i", "kbd", "main", "mark", "nav", "noscript", "rp", "rt", "ruby", "s", "samp", "section", "small", "strike", "strong", "sub", "summary", "sup", "tt", "u", "var", "wbr", "search", "nobr", "noembed", "noframes", "plaintext", "rb", "rtc", "xmp",
    };
}
