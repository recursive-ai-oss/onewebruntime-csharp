using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>
/// Reads the pair at an index of a pair iterable (Web IDL 3.7.9) without walking the list from the start on every step. The engine asks for
/// the pair at index 0, 1, 2, … on each <c>next()</c>; a cursor per source keeps its enumerator where the last read stopped, so iterating a
/// collection of n pairs costs n steps, not n²/2. A read at any other index, or after the collection changed (its enumerator throws), starts
/// again from the beginning, so the answer is always the pair currently at that index, as the specification's live index requires.
/// </summary>
/// <remarks>Threading: the event-loop thread. Two iterators interleaved over one object only cost the restarts.</remarks>
internal sealed class PairCursor<TKey, TValue>
{
    private static readonly ConditionalWeakTable<object, PairCursor<TKey, TValue>> s_cursors = new();

    private IEnumerator<KeyValuePair<TKey, TValue>>? _enumerator;
    private int _next;

    /// <summary>The pair at <paramref name="index"/> of <paramref name="source"/>, or false at and past the end.</summary>
    public static bool At(IEnumerable<KeyValuePair<TKey, TValue>> source, int index, out KeyValuePair<TKey, TValue> pair) =>
        s_cursors.GetValue(source, static _ => new PairCursor<TKey, TValue>()).Read(source, index, out pair);

    private bool Read(IEnumerable<KeyValuePair<TKey, TValue>> source, int index, out KeyValuePair<TKey, TValue> pair)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (_enumerator is null || index != _next)
                {
                    Reset();
                    _enumerator = source.GetEnumerator();
                    for (int skipped = 0; skipped < index; skipped++)
                    {
                        if (!_enumerator.MoveNext())
                        {
                            Reset();
                            pair = default;
                            return false;
                        }
                    }

                    _next = index;
                }

                if (_enumerator.MoveNext())
                {
                    pair = _enumerator.Current;
                    _next = index + 1;
                    return true;
                }

                Reset();
                pair = default;
                return false;
            }
            catch (System.InvalidOperationException) when (attempt == 0)
            {
                // The collection changed under the enumerator: read again from the start.
                Reset();
            }
        }

        pair = default;
        return false;
    }

    private void Reset()
    {
        _enumerator?.Dispose();
        _enumerator = null;
        _next = 0;
    }
}
