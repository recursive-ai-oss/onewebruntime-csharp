using System;
using RecursiveAI.OneHtml;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary><c>captureEvents()</c> does nothing (DOM §4.5).</summary>
    public virtual partial void CaptureEvents()
    {
    }

    /// <summary><c>releaseEvents()</c> does nothing (DOM §4.5).</summary>
    public virtual partial void ReleaseEvents()
    {
    }

    /// <summary><c>clear()</c> does nothing (HTML §16.3).</summary>
    public virtual partial void Clear()
    {
    }

    /// <summary>
    /// <c>domain</c> (HTML §7.1.1.2): the host of the document's URL, empty for an opaque origin. Origins cannot be relaxed: setting it to
    /// the host or a parent domain of the host is accepted and changes nothing.
    /// </summary>
    /// <exception cref="DomException"><c>SecurityError</c> for any other value.</exception>
    public virtual partial string Domain
    {
        get => Uri.TryCreate(URL, UriKind.Absolute, out Uri? url) && url.Scheme is "http" or "https" ? url.Host : string.Empty;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            string host = Domain;
            if (host.Length == 0 || !(value.Equals(host, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + value, StringComparison.OrdinalIgnoreCase) && value.Contains('.', StringComparison.Ordinal)))
            {
                throw WebErrors.Dom("'" + value + "' is not a suffix of '" + host + "'.", "SecurityError");
            }
        }
    }

    // The editing commands the live page runs, plus the clipboard ones (execCommand draft).
    private bool IsCommand(string commandId) =>
        commandId.ToLowerInvariant() is "copy" or "cut" ||
        Ctx.InputLayout is not null && commandId.ToLowerInvariant() is "inserttext" or "delete" or "forwarddelete" or "insertparagraph" or "insertlinebreak" or "selectall" or "undo" or "redo";

    /// <summary><c>queryCommandSupported(commandId)</c>: whether <c>execCommand</c> knows the command.</summary>
    public virtual partial bool QueryCommandSupported(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        return IsCommand(commandId);
    }

    /// <summary><c>queryCommandEnabled(commandId)</c>: a supported command; copy and cut also need user activation.</summary>
    public virtual partial bool QueryCommandEnabled(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        return IsCommand(commandId) && (commandId.ToLowerInvariant() is not ("copy" or "cut") || Ctx.Activation.HasTransient);
    }

    /// <summary><c>queryCommandIndeterm(commandId)</c>: false, no supported command has a mixed state.</summary>
    public virtual partial bool QueryCommandIndeterm(string commandId) => false;

    /// <summary><c>queryCommandState(commandId)</c>: false, no supported command has a state.</summary>
    public virtual partial bool QueryCommandState(string commandId) => false;

    /// <summary><c>queryCommandValue(commandId)</c>: empty, no supported command has a value.</summary>
    public virtual partial string QueryCommandValue(string commandId) => string.Empty;

    /// <summary><c>moveBefore(node, child)</c> (DOM §4.2.6).</summary>
    protected virtual partial void MoveBeforeCore(Node node, Node? child) => Move.Before(this, node, child);
}

public partial class Element
{
    /// <summary><c>moveBefore(node, child)</c> (DOM §4.2.6).</summary>
    protected virtual partial void MoveBeforeCore(Node node, Node? child) => Move.Before(this, node, child);

    /// <summary><c>ariaNotify(announcement)</c>: no assistive technology listens through this library, so nothing is announced.</summary>
    public virtual partial void AriaNotify(string announcement, WaiAria.AriaNotificationOptions? options)
    {
    }
}

public partial class DocumentFragment
{
    /// <summary><c>moveBefore(node, child)</c> (DOM §4.2.6).</summary>
    protected virtual partial void MoveBeforeCore(Node node, Node? child) => Move.Before(this, node, child);
}

internal static class Move
{
    // The checks of DOM's "move" (§4.2.3). The move itself removes and inserts: the mutable layer has no state-preserving move, so
    // focus and custom-element connection are handled as for insertBefore.
    internal static void Before(Node parent, Node node, Node? child)
    {
        ArgumentNullException.ThrowIfNull(node);
        var root = new GetRootNodeOptions { Composed = true };
        if (!ReferenceEquals(parent.GetRootNode(root), node.GetRootNode(root)) || node.MNode.Kind is not (NodeKind.Element or NodeKind.Text or NodeKind.Comment))
        {
            throw WebErrors.Dom("The node cannot be moved there.", "HierarchyRequestError");
        }
        parent.InsertBefore(node, ReferenceEquals(child, node) ? node.NextSibling : child);
    }
}
