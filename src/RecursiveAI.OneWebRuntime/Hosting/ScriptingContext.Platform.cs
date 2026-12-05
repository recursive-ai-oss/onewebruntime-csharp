using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Url;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>The window-level platform state of an environment: the document's URL and session history, messaging, and the seams <c>navigator</c> and navigation read.</summary>
public sealed partial class ScriptingContext
{
    [ThreadStatic]
    private static ScriptingContext? s_current;

    private SessionHistory? _history;
    private MessagingHub? _messaging;
    private readonly string _opaqueKey = "null#" + Interlocked.Increment(ref s_environments).ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static int s_environments;

    /// <summary>
    /// The environment whose code is running on this thread: the one whose loop is running a task, or the one a caller made current with
    /// <see cref="MakeCurrent"/>. Platform constructors (<c>new MessageChannel()</c>, <c>new BroadcastChannel(name)</c>) read it.
    /// </summary>
    public static ScriptingContext? Current => s_current ?? HtmlEventLoop.Running?.Owner as ScriptingContext;

    /// <summary>Makes this environment the current one on this thread until the result is disposed, for C# code that creates platform objects outside a loop task.</summary>
    /// <returns>The scope; dispose it to restore the previous environment.</returns>
    public IDisposable MakeCurrent()
    {
        ScriptingContext? previous = s_current;
        s_current = this;
        return new CurrentScope(previous);
    }

    private sealed class CurrentScope(ScriptingContext? previous) : IDisposable
    {
        public void Dispose() => s_current = previous;
    }

    internal WebHost Host => _host;

    /// <summary>
    /// Tells the document that the user acted on it (HTML §6.4.3 "activation notification"): a host that feeds input to the page some other way than through
    /// the renderer calls this for the input that triggers activation (a press of a pointer button, a key other than Escape).
    /// </summary>
    public void NotifyUserActivation() => Dom?.Activation.Activate();

    /// <summary>
    /// The user asked to copy (or cut) the selection, as the Ctrl+C or Ctrl+X shortcut does (Clipboard API §6.2): fires <c>copy</c> (<c>cut</c>) at the
    /// focused element, then writes the selection or what the page left in <c>clipboardData</c> to the host's clipboard.
    /// </summary>
    /// <param name="cut">True to cut: a text control's selection is also removed.</param>
    /// <returns>False when the host has no clipboard.</returns>
    public bool CopySelection(bool cut = false) => Dom is { } dom && Clipboard.ClipboardEvents.CopyOrCut(dom, cut);

    /// <summary>
    /// The user asked to paste, as Ctrl+V does: fires <c>paste</c> at the focused element with the clipboard's data and, when the page did not cancel it, inserts
    /// the text into a focused text control.
    /// </summary>
    /// <returns>False when the host has no clipboard.</returns>
    public Task<bool> PasteClipboard() => Dom is { } dom ? Clipboard.ClipboardEvents.PasteAsync(dom) : Task.FromResult(false);

    /// <summary>
    /// Files the user dropped on the page from outside it (HTML §6.11.5): <c>dragenter</c> and <c>dragover</c> at the element under the point, then
    /// <c>drop</c> when <c>dragover</c> was canceled, otherwise <c>dragleave</c>.
    /// </summary>
    /// <param name="x">Viewport x in CSS pixels.</param>
    /// <param name="y">Viewport y in CSS pixels.</param>
    /// <param name="files">The files.</param>
    /// <returns>True when the page accepted the drop by canceling <c>drop</c>.</returns>
    public bool DropFiles(double x, double y, IReadOnlyList<HostDroppedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return Dom?.DragDrop.DropFiles(x, y, files) ?? false;
    }

    /// <summary>The global object as an event target: the window, or the worker global scope of a worker's environment.</summary>
    internal Dom.EventTarget GlobalObject => (Dom.EventTarget?)_window ?? _workerGlobal!;

    /// <summary><c>performance</c> of the global object (the window's or the worker global scope's).</summary>
    internal Timing.Performance GlobalPerformance => _window is { } w ? w.Performance : _workerGlobal!.Performance;

    /// <summary>Where navigations that leave the document go (<see cref="WebHost.Navigation"/>).</summary>
    internal INavigationHost NavigationHost => _host.Navigation;

    /// <summary>The same-document session history, made on first use.</summary>
    internal SessionHistory SessionHistory => _history ??= new SessionHistory(this, _documentUrl);

    /// <summary>The messaging state (ports, clone host), made on first use.</summary>
    internal MessagingHub Messaging => _messaging ??= new MessagingHub(this);

    /// <summary>
    /// The seam through which script values (objects of the realm) are structured-cloned for <c>postMessage</c>, <c>history.pushState</c> and
    /// <c>structuredClone</c>. The bindings set it; until then only C# values clone.
    /// </summary>
    internal IForeignCloneHost? ForeignCloneHost { get; set; }

    /// <summary>The document's URL as of now (HTML "document's URL"); changes with fragment navigations and the History API.</summary>
    public Uri DocumentUrl => _documentUrl;

    /// <summary>The document's origin serialized (HTML §7.5.1 "ASCII serialization of an origin"): <c>https://app.test</c>, or <c>null</c> for an opaque origin.</summary>
    internal string OriginString => DocumentStorage.OriginOf(_documentUrl);

    /// <summary>What "storage key" compares: the origin, or a key no other environment shares when the origin is opaque.</summary>
    internal string StorageKey => OriginString == "null" ? _opaqueKey : OriginString;

    /// <summary>The steps that follow a change of the document's URL: relative URLs now resolve against it.</summary>
    internal void OnDocumentUrlChanged(UrlRecord url)
    {
        _documentUrl = SessionHistory.AsUri(url);
        Modules.DocumentUrl = _documentUrl;
        if (Dom is not null)
        {
            Dom.DocumentUrl = _documentUrl;
        }
    }

    /// <summary>
    /// Tells the environment that connectivity changed (HTML §8.9.1 "navigator.onLine"): updates <c>navigator.onLine</c> and fires <c>online</c> or
    /// <c>offline</c> at the window in a DOM manipulation task. Does nothing when the value is unchanged.
    /// </summary>
    /// <param name="online">The new state.</param>
    public void SetOnLine(bool online)
    {
        if (_onLine == online)
        {
            return;
        }

        _onLine = online;
        Loop.QueueTask(TaskSource.DomManipulation, () =>
            GlobalObject.DispatchEventReportingErrors(new Dom.Event(online ? "online" : "offline"), Loop));
    }

    private bool? _onLineState;

    private bool _onLine
    {
        get => _onLineState ?? _host.Navigator.OnLine;
        set => _onLineState = value;
    }

    internal bool OnLine => _onLine;
}
