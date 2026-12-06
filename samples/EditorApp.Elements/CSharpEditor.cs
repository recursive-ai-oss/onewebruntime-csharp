using EditorApp.CodeMirror;
using RecursiveAI.OneWebRuntime.Corpus;
using RecursiveAI.OneWebRuntime.Proxies;

namespace EditorApp;

/// <summary>
/// An editor made from C#: the state, the view, the transactions and the update listener are CodeMirror's own objects, typed by the proxies
/// generated from its declarations; the listener is a C# delegate. The editor sits in the page's <c>#csharp-editor</c> box.
/// </summary>
public sealed class CSharpEditor : IDisposable
{
    private readonly IAppDriver _app;

    /// <summary>One line per update the listener saw: what changed and the document's length after it.</summary>
    public List<string> Updates { get; } = [];

    /// <summary>CodeMirror's view.</summary>
    public EditorView View { get; }

    /// <summary>Makes an editor with the basic setup and a document of two lines, and an update listener.</summary>
    /// <param name="app">A mounted app.</param>
    private CSharpEditor(IAppDriver app)
    {
        _app = app;
        var parent = app.Document.GetElementById("csharp-editor")!;
        var listener = EditorView.UpdateListener.Of(update =>
            Updates.Add((update.DocChanged ? "doc " : "") + (update.SelectionSet ? "selection " : "") + (update.FocusChanged ? "focus " : "") + "length=" + update.State.Doc.Length));
        View = new EditorView(new EditorViewConfig
        {
            Parent = parent,
            State = EditorState.Create(new EditorStateConfig
            {
                Doc = "first line\nsecond line",
                Extensions = JsBridge.ToValue(new object?[] { CodeMirrorExports.BasicSetup, listener }),
            }),
        });
    }

    /// <summary>Makes the editor and waits for the page to settle.</summary>
    /// <param name="app">A mounted app.</param>
    public static async Task<CSharpEditor> CreateAsync(IAppDriver app)
    {
        var editor = new CSharpEditor(app);
        await app.WaitIdleAsync().ConfigureAwait(true);
        return editor;
    }

    /// <summary>The document's text.</summary>
    public string Text => View.State.Doc.ToString();

    /// <summary>Inserts text at a position with a transaction.</summary>
    /// <param name="position">A document offset.</param>
    /// <param name="text">The text to insert.</param>
    public async Task InsertAsync(int position, string text)
    {
        View.Dispatch(new TransactionSpec { Changes = JsBridge.ToValue(new Dictionary<string, object?> { ["from"] = position, ["insert"] = text }) });
        await _app.WaitIdleAsync().ConfigureAwait(true);
    }

    /// <summary>Moves the cursor to a position (a selection with <paramref name="anchor"/> and <paramref name="head"/> selects).</summary>
    /// <param name="anchor">Where the selection starts.</param>
    /// <param name="head">Where it ends; the cursor when it equals <paramref name="anchor"/>.</param>
    public async Task SelectAsync(int anchor, int head)
    {
        View.Dispatch(new TransactionSpec { Selection = new TransactionSpecSelection { Anchor = anchor, Head = head } });
        await _app.WaitIdleAsync().ConfigureAwait(true);
    }

    /// <summary>Destroys the view (CodeMirror removes its DOM and listeners).</summary>
    public void Dispose()
    {
        View.Destroy();
    }
}
