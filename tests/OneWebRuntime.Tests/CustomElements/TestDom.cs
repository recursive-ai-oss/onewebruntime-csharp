using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// A real document for custom element tests: the DOM behaviour over a mutable tree, joined to the real event loop on a manual host
/// context. Nothing is stubbed; <see cref="Run"/> lets the loop take its turns.
/// </summary>
internal sealed class TestDom : IDisposable
{
    private readonly DomHost _dom;

    public TestDom(string html)
    {
        Document = MutableDocument.Parse(html);
        Console = new RecordingConsole();
        HostContext = new ManualSynchronizationContext();
        Loop = new HtmlEventLoop(HostContext, Console);
        Reported = [];
        Loop.ExceptionObserver = r => Reported.Add(r.Exception ?? new InvalidOperationException(r.Message));
        _dom = new DomHost(Document, new WebHost { Console = Console, SynchronizationContext = HostContext });
        _dom.AttachLoop(Loop);
        _dom.MakeCurrent();
        Host = _dom.CustomElements!;
    }

    public MutableDocument Document { get; }

    public RecordingConsole Console { get; }

    public ManualSynchronizationContext HostContext { get; }

    public HtmlEventLoop Loop { get; }

    public CustomElementsHost Host { get; }

    public List<Exception> Reported { get; }

    public RecursiveAI.OneWebRuntime.Html.CustomElementRegistry Registry => Host.Registry;

    /// <summary>The page's document object.</summary>
    public RecursiveAI.OneWebRuntime.Dom.Document DocumentObject => (RecursiveAI.OneWebRuntime.Dom.Document)_dom.Wrap(Document.Root)!;

    /// <summary>True while a microtask checkpoint request is waiting for the loop.</summary>
    public bool HasPendingMicrotasks => !Loop.Microtasks.IsEmpty;

    /// <summary>Lets the loop run until nothing is waiting: queued microtask checkpoints and tasks.</summary>
    public void Run() => HostContext.RunUntilEmpty();

    public MutableNode Find(string id) => Document.Root.GetElementById(id);

    public HTMLElement? TryGetElement(MutableNode node) => ((IDomBridge)_dom).TryGetElement(node);

    public HTMLElement GetElement(MutableNode node) => ((IDomBridge)_dom).GetElement(node);

    public static MutableNode NodeOf(RecursiveAI.OneWebRuntime.Dom.Node node) => node.MNode;

    public void Dispose() => _dom.Dispose();

    /// <summary>Runs <paramref name="action"/> in the <c>[CEReactions]</c> bracket, as a generated binding would.</summary>
    public void Reactions(Action action)
    {
        using (Host.EnterReactions())
        {
            action();
        }
    }
}
