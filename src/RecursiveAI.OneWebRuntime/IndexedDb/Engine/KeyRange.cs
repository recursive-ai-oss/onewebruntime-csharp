using System;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>A key range (IndexedDB §2.9): optional bounds, each open or closed. Immutable.</summary>
internal sealed class KeyRange
{
    /// <summary>The range that contains every key.</summary>
    public static KeyRange Unbounded { get; } = new(null, null, false, false);

    private KeyRange(Key? lower, Key? upper, bool lowerOpen, bool upperOpen)
    {
        Lower = lower;
        Upper = upper;
        LowerOpen = lowerOpen;
        UpperOpen = upperOpen;
    }

    /// <summary>The lower bound, or null.</summary>
    public Key? Lower { get; }

    /// <summary>The upper bound, or null.</summary>
    public Key? Upper { get; }

    /// <summary>True when <see cref="Lower"/> is excluded.</summary>
    public bool LowerOpen { get; }

    /// <summary>True when <see cref="Upper"/> is excluded.</summary>
    public bool UpperOpen { get; }

    /// <summary>True when the range has no bounds.</summary>
    public bool IsUnbounded => Lower is null && Upper is null;

    /// <summary><c>IDBKeyRange.only(key)</c>.</summary>
    public static KeyRange Only(Key key) => new(key, key, false, false);

    /// <summary><c>IDBKeyRange.lowerBound(key, open)</c>.</summary>
    public static KeyRange LowerBound(Key key, bool open) => new(key, null, open, true);

    /// <summary><c>IDBKeyRange.upperBound(key, open)</c>.</summary>
    public static KeyRange UpperBound(Key key, bool open) => new(null, key, true, open);

    /// <summary><c>IDBKeyRange.bound(lower, upper, lowerOpen, upperOpen)</c> (IndexedDB §4.7).</summary>
    /// <exception cref="DomError"><c>DataError</c> when lower is above upper, or equal to it with either side open.</exception>
    public static KeyRange Bound(Key lower, Key upper, bool lowerOpen, bool upperOpen)
    {
        int c = Key.Compare(lower, upper);
        if (c > 0 || (c == 0 && (lowerOpen || upperOpen)))
        {
            throw new DomError("DataError", "The lower key is greater than the upper key, or the bounds are equal and one is open.");
        }
        return new KeyRange(lower, upper, lowerOpen, upperOpen);
    }

    /// <summary>IndexedDB §2.9 "a key is in a key range".</summary>
    public bool Contains(Key key)
    {
        if (Lower is not null)
        {
            int c = Key.Compare(Lower, key);
            if (c > 0 || (c == 0 && LowerOpen))
            {
                return false;
            }
        }
        if (Upper is not null)
        {
            int c = Key.Compare(Upper, key);
            if (c < 0 || (c == 0 && UpperOpen))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>True when the key is below the range (before its lower bound).</summary>
    public bool IsBelow(Key key)
    {
        if (Lower is null)
        {
            return false;
        }
        int c = Key.Compare(key, Lower);
        return c < 0 || (c == 0 && LowerOpen);
    }

    /// <summary>True when the key is above the range (after its upper bound).</summary>
    public bool IsAbove(Key key)
    {
        if (Upper is null)
        {
            return false;
        }
        int c = Key.Compare(key, Upper);
        return c > 0 || (c == 0 && UpperOpen);
    }
}
