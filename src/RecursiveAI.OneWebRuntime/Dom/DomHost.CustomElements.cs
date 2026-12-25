using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

// The document's custom element machinery and the bridge it uses to reach this DOM behaviour (HTML §4.13).
internal sealed partial class DomHost : IDomBridge
{
    private CustomElementsHost? _customElements;
    private HtmlEventLoop? _loop;
    private Func<bool>? _scriptStackIsEmpty;

    /// <summary>
    /// Joins this document to its event loop. Custom elements need it: the backup element queue is drained from the loop's microtask
    /// queue and exceptions from constructors and callbacks are reported through it.
    /// </summary>
    /// <param name="loop">The document's event loop.</param>
    /// <param name="scriptStackIsEmpty">Whether no script is running; the parser's pre-construction microtask checkpoint runs only then. Null: always.</param>
    internal void AttachLoop(HtmlEventLoop loop, Func<bool>? scriptStackIsEmpty = null)
    {
        ArgumentNullException.ThrowIfNull(loop);
        _loop = loop;
        loop.SweepFor(this);
        _scriptStackIsEmpty = scriptStackIsEmpty;
        _ = Styles;
        if (Seams.ImageDecoder is { } decoder && Images is null)
        {
            Images = new Html.ImageHost(this, decoder);
        }

        TextTracks ??= new Html.TextTrackHost(this);
        if (Seams.Playback is { } playback && Media is null)
        {
            Media = new Html.MediaHost(this, playback);
        }
    }

    /// <summary>The document's media elements; null when the host has no media player.</summary>
    internal Html.MediaHost? Media { get; private set; }

    /// <summary>The loading of the document's <c>track</c> elements; null when it has no event loop.</summary>
    internal Html.TextTrackHost? TextTracks { get; private set; }

    /// <summary>The loading of the document's <c>img</c> elements; null when the host has no image decoder.</summary>
    internal Html.ImageHost? Images { get; private set; }

    /// <summary>The document's event loop, or null when it has none.</summary>
    internal HtmlEventLoop? Loop => _loop;

    /// <summary>
    /// The custom element machinery of the document, made on first use; null when the document has no event loop (it has no browsing
    /// context, so it has no custom element registry either).
    /// </summary>
    internal CustomElementsHost? CustomElements => _customElements ?? (_loop is { } loop ? CreateCustomElements(loop) : null);

    // Apart from the property: the lambda's closure would otherwise be allocated on every read.
    private CustomElementsHost CreateCustomElements(HtmlEventLoop loop)
    {
        _customElements = new CustomElementsHost(Document, this, loop.Microtasks, Seams)
        {
            ExceptionReporter = e => loop.ReportException(ErrorReport.FromException(e)),
        };
        if (_scriptStackIsEmpty is { } empty)
        {
            _customElements.ScriptStackIsEmpty = empty;
        }

        return _customElements;
    }

    /// <summary>The custom element machinery if something already made it (a registry exists); never creates it.</summary>
    internal CustomElementsHost? CustomElementsIfCreated => _customElements;

    HTMLElement? IDomBridge.TryGetElement(MutableNode node) => _table.TryGet(node, out var existing) ? existing as HTMLElement : null;

    HTMLElement IDomBridge.GetElement(MutableNode node) => (HTMLElement)Wrap(node)!;

    void IDomBridge.Bind(HTMLElement element, MutableNode node) => Register(element, node);

    MutableNode IDomBridge.NodeOf(Node node) => node.MNode;

    NodeList IDomBridge.CreateNodeList(IReadOnlyList<MutableNode> nodes)
    {
        var items = new List<Node>(nodes.Count);
        foreach (var n in nodes)
        {
            items.Add(Wrap(n)!);
        }

        return new StaticNodeList(items);
    }

    bool IDomBridge.FireEvent(Node target, string type, bool bubbles, bool cancelable) =>
        target.DispatchEvent(new Event(type, new EventInit { Bubbles = bubbles, Cancelable = cancelable }));
}
