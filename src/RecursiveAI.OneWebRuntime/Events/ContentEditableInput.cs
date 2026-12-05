using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using H = RecursiveAI.OneHtml.Events;

namespace RecursiveAI.OneWebRuntime.Events;

// Typing into an editing host (HTML §6.8 "editing host"; Input Events Level 2 §5). A text control is edited by the renderer; the text of an element with
// the contenteditable attribute is the platform's: the Selection API and the DOM it edits are here.
internal sealed partial class InputBridge
{
    // Called with a printable key's keypress that no listener canceled (UI Events §4.5: the key's default action is to insert its character).
    private void OnKeyPressDefaultAction(H.DomEvent e)
    {
        if (!e.IsTrusted || e.DefaultPrevented || e is not H.KeyboardEvent key)
        {
            return;
        }
        if ((key.Modifiers & (H.EventModifiers.Control | H.EventModifiers.Alt | H.EventModifiers.Meta)) != 0 || key.CharCode == 0 || key.Key.Length == 0 || key.Key is "Enter")
        {
            return;
        }
        InsertText(key.Key);
    }

    /// <summary>
    /// The default action of text input at an editing host (Input Events §5.1.1 <c>insertText</c>): fires a cancelable <c>beforeinput</c> at the host,
    /// replaces the selection with the text unless that was canceled, and fires <c>input</c>.
    /// </summary>
    /// <param name="text">The text typed.</param>
    /// <returns>True when the selection was in an editing host, whether or not a listener canceled the edit.</returns>
    internal bool InsertText(string text)
    {
        // Workaround: onerender: a renderer that edits contenteditable text would own this; it edits text controls only.
        Document document = _host.DocumentObject;
        if (document.GetSelection() is not { RangeCount: > 0 } selection || selection.GetRangeAt(0) is not { } range)
        {
            return false;
        }
        if (EditingHostOf(range.StartContainer) is not { } host || EditingHostOf(range.EndContainer) != host)
        {
            return false;
        }

        // Step 1 of "input events": beforeinput at the host, with the range the edit would replace.
        var before = new InputEvent("beforeinput", new InputEventInit
        {
            Bubbles = true,
            Cancelable = true,
            Composed = true,
            InputType = "insertText",
            Data = text,
            TargetRanges = [new StaticRange(new StaticRangeInit { StartContainer = range.StartContainer, StartOffset = range.StartOffset, EndContainer = range.EndContainer, EndOffset = range.EndOffset })],
        });
        if (!Fire.Dispatch(host, before))
        {
            return true;
        }
        // A listener may have moved the selection; the edit goes where it is now.
        if (selection.RangeCount == 0 || selection.GetRangeAt(0) is not { } current || EditingHostOf(current.StartContainer) != host)
        {
            return true;
        }
        range = current;
        if (!range.Collapsed)
        {
            range.DeleteContents();
        }

        Node container = range.StartContainer;
        uint offset = range.StartOffset;
        if (container is Text data)
        {
            data.InsertData(offset, text);
            selection.Collapse(data, offset + (uint)text.Length);
        }
        else
        {
            // Between children: join the text node before the caret, or make one; a line holding only a placeholder <br> gives the placeholder up.
            IReadOnlyList<Node> children = [.. container.ChildNodes];
            if (children.Count == 1 && children[0] is HTMLBRElement && offset <= 1)
            {
                container.RemoveChild(children[0]);
                children = [];
                offset = 0;
            }
            if (offset > 0 && offset <= children.Count && children[(int)offset - 1] is Text before1)
            {
                before1.AppendData(text);
                selection.Collapse(before1, (uint)before1.Length);
            }
            else
            {
                Text made = document.CreateTextNode(text);
                container.InsertBefore(made, offset < children.Count ? children[(int)offset] : null);
                selection.Collapse(made, (uint)text.Length);
            }
        }

        Fire.Dispatch(host, new InputEvent("input", new InputEventInit { Bubbles = true, Composed = true, InputType = "insertText", Data = text }));
        return true;
    }

    // HTML §6.8: the editing host of a node is its nearest inclusive ancestor element whose contenteditable state is true (or plaintext-only) and whose parent is not editable.
    private static HTMLElement? EditingHostOf(Node node)
    {
        HTMLElement? host = null;
        for (Node? n = node; n is not null; n = n.ParentNode)
        {
            if (n is HTMLInputElement or HTMLTextAreaElement)
            {
                return null;
            }
            if (n is HTMLElement { IsContentEditable: true } element)
            {
                host = element;
            }
            else if (n is Element)
            {
                break;
            }
        }
        return host;
    }
}
