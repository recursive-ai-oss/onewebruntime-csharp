using System;
using System.Collections;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>
/// <c>DOMStringList</c> (HTML §2.7.1.2, legacy): a read-only, ordered list of strings. The lists IndexedDB hands out
/// (<c>objectStoreNames</c>, <c>indexNames</c>) are snapshots of the names at the time of the call, in code unit order.
/// </summary>
/// <remarks>Threading: immutable once made; any thread.</remarks>
public partial class DOMStringList : IReadOnlyList<string>
{
    private string[] _items = [];

    /// <summary>Makes a list over a snapshot of <paramref name="items"/>.</summary>
    internal static DOMStringList Of(IReadOnlyList<string> items)
    {
        var list = new DOMStringList();
        var copy = new string[items.Count];
        for (int i = 0; i < copy.Length; i++)
        {
            copy[i] = items[i];
        }
        list._items = copy;
        return list;
    }

    /// <summary>The number of strings.</summary>
    public virtual partial uint Length => (uint)_items.Length;

    /// <summary>The string at <paramref name="index"/>, or null when the index is out of range.</summary>
    /// <param name="index">The position.</param>
    public virtual partial string? Item(uint index) => index < (uint)_items.Length ? _items[(int)index] : null;

    /// <summary>True when the list holds <paramref name="string"/>, compared by code units.</summary>
    /// <param name="string">The string to look for.</param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "The parameter name comes from the IDL.")]
    public virtual partial bool Contains(string @string)
    {
        ArgumentNullException.ThrowIfNull(@string);
        foreach (string s in _items)
        {
            if (string.Equals(s, @string, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    int IReadOnlyCollection<string>.Count => _items.Length;

    string IReadOnlyList<string>.this[int index] => _items[index];

    /// <inheritdoc />
    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
