namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Document
{
    /// <summary>
    /// Implements <c>execCommand()</c>. <c>copy</c> and <c>cut</c> (Clipboard API §6.2.1) run when the document has transient activation, as a user's
    /// gesture would; <c>paste</c> is refused, since a page may not read the clipboard that way. The editing commands the renderer supports
    /// (among them <c>insertText</c>, <c>delete</c>, <c>forwardDelete</c>, <c>insertParagraph</c>, <c>insertLineBreak</c>, <c>selectAll</c>, <c>undo</c>,
    /// <c>redo</c> and the inline formatting commands such as <c>bold</c>) act on the editing host or text control that holds the selection and fire
    /// <c>beforeinput</c> and <c>input</c> as keys do. A command the renderer does not support answers false.
    /// </summary>
    protected virtual partial bool ExecCommandCore(string commandId, bool showUI, string value)
    {
        System.ArgumentNullException.ThrowIfNull(commandId);
        string command = commandId.ToLowerInvariant();
        if (command is "copy" or "cut")
        {
            return Ctx.Activation.HasTransient && Clipboard.ClipboardEvents.CopyOrCut(Ctx, command == "cut");
        }

        if (command == "paste" || Ctx.InputLayout is not { } input)
        {
            return false;
        }

        return input.ExecCommand(command, value ?? string.Empty);
    }
}
