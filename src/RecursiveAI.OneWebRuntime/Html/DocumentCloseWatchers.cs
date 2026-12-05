using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>The close watchers of the document, oldest first.</summary>
    internal List<CloseWatcher> CloseWatchers { get; } = [];

    // HTML "process close watchers": the newest watcher gets the request.
    private CloseWatcher? NewestCloseWatcher => CloseWatchers.Count == 0 ? null : CloseWatchers[^1];
}
