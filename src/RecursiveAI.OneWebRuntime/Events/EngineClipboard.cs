using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Events;

/// <summary>
/// A layout provider whose renderer edits text itself raises <c>copy</c>, <c>cut</c> and <c>paste</c> with data of its own; this is how
/// scripts are given it.
/// </summary>
internal interface IEngineClipboard
{
    /// <summary>The data of the renderer's clipboard event <paramref name="engineEvent"/>; null when that is no such event.</summary>
    IEngineClipboardData? DataOf(object engineEvent);
}

/// <summary>The strings of one renderer clipboard event, while it is being dispatched.</summary>
internal interface IEngineClipboardData
{
    /// <summary>The strings it holds, by type.</summary>
    IEnumerable<(string Type, string Data)> Read();

    /// <summary>Replaces what it holds; only a <c>copy</c> or <c>cut</c> takes it.</summary>
    void Write(IEnumerable<(string Type, string Data)> strings);
}
