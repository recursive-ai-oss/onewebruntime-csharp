using System;
using System.Collections.Generic;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneWebRuntime.Html;

namespace RecursiveAI.OneWebRuntime.Dom;

public partial class Element
{
    internal static Element NewElement() => new();
}

/// <summary>The behaviour of <c>CharacterData</c> (DOM §4.10) with the ChildNode and NonDocumentTypeChildNode members.</summary>
public partial class CharacterData
{
    /// <summary>Implements <c>data</c>.</summary>
    public virtual partial string Data
    {
        get => MNode.Data;
        set => Run(() => MNode.SetData(value ?? string.Empty));
    }

    /// <summary>Implements <c>length</c>, in UTF-16 code units.</summary>
    public virtual partial uint Length => (uint)MNode.Data.Length;

    /// <summary>Implements <c>previousElementSibling</c>.</summary>
    public virtual partial Element? PreviousElementSibling => PreviousElementSiblingCore;

    /// <summary>Implements <c>nextElementSibling</c>.</summary>
    public virtual partial Element? NextElementSibling => NextElementSiblingCore;

    /// <summary>Implements <c>substringData(offset, count)</c>.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="offset"/> is past the end.</exception>
    public virtual partial string SubstringData(uint offset, uint count)
    {
        var data = MNode.Data;
        if (offset > data.Length)
        {
            throw new DomException("The offset is past the end of the data.", "IndexSizeError");
        }
        return data.Substring((int)offset, (int)Math.Min(count, (uint)(data.Length - (int)offset)));
    }

    /// <summary>Implements <c>appendData(data)</c>.</summary>
    public virtual partial void AppendData(string data) => Run(() => MNode.AppendData(data));

    /// <summary>Implements <c>insertData(offset, data)</c>.</summary>
    public virtual partial void InsertData(uint offset, string data) => Run(() => MNode.InsertData(ToInt(offset), data));

    /// <summary>Implements <c>deleteData(offset, count)</c>.</summary>
    public virtual partial void DeleteData(uint offset, uint count) => Run(() => MNode.DeleteData(ToInt(offset), ToInt(count)));

    /// <summary>Implements <c>replaceData(offset, count, data)</c>.</summary>
    public virtual partial void ReplaceData(uint offset, uint count, string data) => Run(() => MNode.ReplaceData(ToInt(offset), ToInt(count), data));

    private static int ToInt(uint v) => v > int.MaxValue ? int.MaxValue : (int)v;

    /// <summary>Implements <c>before(...nodes)</c>.</summary>
    protected virtual partial void BeforeCore(params IReadOnlyList<Union<Node, string>> nodes) => BeforeImpl(nodes);

    /// <summary>Implements <c>after(...nodes)</c>.</summary>
    protected virtual partial void AfterCore(params IReadOnlyList<Union<Node, string>> nodes) => AfterImpl(nodes);

    /// <summary>Implements <c>replaceWith(...nodes)</c>.</summary>
    protected virtual partial void ReplaceWithCore(params IReadOnlyList<Union<Node, string>> nodes) => ReplaceWithImpl(nodes);

    /// <summary>Implements <c>remove()</c>.</summary>
    protected virtual partial void RemoveCore() => RemoveImpl();
}

public partial class Text
{
    internal static Text NewText() => new(default(InheritanceToken));

    /// <summary>Implements <c>wholeText</c>: the data of the contiguous text nodes around this one.</summary>
    public virtual partial string WholeText
    {
        get
        {
            var first = MNode;
            while (first.PreviousSibling is { IsNull: false } p && p.Kind == NodeKind.Text)
            {
                first = p;
            }
            var sb = new System.Text.StringBuilder();
            for (var n = first; !n.IsNull && n.Kind == NodeKind.Text; n = n.NextSibling)
            {
                sb.Append(n.Data);
            }
            return sb.ToString();
        }
    }

    /// <summary>Implements <c>assignedSlot</c> (Slottable): the slot in an open shadow root this node is assigned to.</summary>
    public virtual partial HTMLSlotElement? AssignedSlot => (HTMLSlotElement?)Ctx.Wrap(MNode.GetAssignedSlot(openOnly: true));

    /// <summary>Implements <c>splitText(offset)</c> (DOM §4.11 "split a Text node"). Live ranges are adjusted by the document's live tracker only for insertions and removals.</summary>
    /// <exception cref="DomException"><c>IndexSizeError</c> when <paramref name="offset"/> is past the end.</exception>
    public virtual partial Text SplitText(uint offset)
    {
        var data = MNode.Data;
        if (offset > data.Length)
        {
            throw new DomException("The offset is past the end of the data.", "IndexSizeError");
        }
        int at = (int)offset;
        return Run(() =>
        {
            var tail = Doc.CreateTextNode(data.Substring(at));
            var parent = MNode.Parent;
            if (!parent.IsNull)
            {
                parent.InsertBefore(tail, MNode.NextSibling);
            }
            MNode.ReplaceData(at, data.Length - at, string.Empty);
            return (Text)Ctx.Wrap(tail)!;
        });
    }
}

public partial class Comment
{
    internal static Comment NewComment() => new(default(InheritanceToken));
}

public partial class ProcessingInstruction
{
    internal static ProcessingInstruction NewProcessingInstruction() => new();
}

public partial class DocumentType
{
    internal static DocumentType NewDocumentType() => new();
}
