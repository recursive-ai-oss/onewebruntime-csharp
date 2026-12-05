namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>
    /// Implements <c>execCommand()</c> for the clipboard commands (Clipboard API §6.2.1): <c>copy</c> and <c>cut</c> run when the document has
    /// transient activation, as a user's gesture would; <c>paste</c> is refused, since a page may not read the clipboard that way. Every other command
    /// is not supported and answers false.
    /// </summary>
    protected virtual partial bool ExecCommandCore(string commandId, bool showUI, string value)
    {
        System.ArgumentNullException.ThrowIfNull(commandId);
        string command = commandId.ToLowerInvariant();
        if (command is not ("copy" or "cut") || !Ctx.Activation.HasTransient)
        {
            return false;
        }

        return Clipboard.ClipboardEvents.CopyOrCut(Ctx, command == "cut");
    }
}
