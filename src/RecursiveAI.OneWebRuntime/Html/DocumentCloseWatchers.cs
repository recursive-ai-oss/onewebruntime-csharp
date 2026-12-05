using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>The close watchers of the document, oldest first.</summary>
    internal List<CloseWatcher> CloseWatchers { get; } = [];

    // HTML "process close watchers": the newest watcher gets the request. Returns whether there was one.
    private bool ProcessCloseWatchers()
    {
        if (CloseWatchers.Count == 0)
        {
            return false;
        }
        CloseWatchers[^1].RequestClose();
        return true;
    }
}
