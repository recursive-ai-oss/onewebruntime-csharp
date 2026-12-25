using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Parsing;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>What <c>document.open</c>, <c>write</c> and <c>close</c> act on (HTML §8.4). Event-loop thread only.</summary>
internal interface IDocumentInput
{
    void Open();

    void Write(string text, bool lineFeed);

    void Close();
}

/// <summary>
/// §8.4 for a document no window shows (<c>createHTMLDocument</c>, <c>DOMParser</c>, a clone, the document of a removed frame): its script-created parser reads what is
/// written inside the call, with scripting disabled, so no script runs and nothing is waited for. The document is not fully active, so its URL
/// stays.
/// </summary>
internal sealed class DetachedDocumentInput : IDocumentInput
{
    private readonly DomHost _host;
    private readonly DocumentInput _input;
    // Counts the opens, so that the end of one parse does not complete the next.
    private int _opens;

    internal DetachedDocumentInput(DomHost host)
    {
        _host = host;
        _input = new DocumentInput(host.Document, new IncrementalParserOptions { ScriptingEnabled = false }, new OpenHost(this));
    }

    public void Open() => _input.Open();

    public void Write(string text, bool lineFeed) => ReadOn(lineFeed ? _input.Writeln(text) : _input.Write(text));

    public void Close() => ReadOn(_input.Close());

    // The parser stops at each script end tag; with scripting disabled there is nothing to do there but to go on.
    private void ReadOn(ParserResult result)
    {
        while (result.Status == ParserStatus.ScriptReady && _input.ActiveParser is { } parser)
        {
            result = parser.Resume();
        }

        if (result.Status == ParserStatus.EndOfDocument)
        {
            Finish();
        }
    }

    // HTML "the end". The standard queues DOMContentLoaded and "complete" as tasks; browsers do all of it before close() returns for a document
    // no window shows, and pages read readyState right after. There is no load event.
    private void Finish()
    {
        Document document = _host.DocumentObject;
        MutableDocument tree = _host.Document;
        int opens = _opens;
        document.UpdateReadiness(DocumentReadyState.Interactive);
        if (opens == _opens)
        {
            EventDispatcher.Dispatch(new EventTargetRef(tree.Root), new DomEvent("DOMContentLoaded", bubbles: true), tree.EventHooks);
        }

        // A listener that opened the document again has begun another parse.
        if (opens == _opens)
        {
            document.UpdateReadiness(DocumentReadyState.Complete);
        }
    }

    private sealed class OpenHost(DetachedDocumentInput owner) : DocumentOpenHost
    {
        public override bool IsXmlDocument(MutableDocument document) => document.IsXmlDocument;

        public override void Opened(MutableDocument document, IncrementalParser parser)
        {
            owner._opens++;
            owner._host.DocumentObject.UpdateReadiness(DocumentReadyState.Loading);
        }
    }
}
