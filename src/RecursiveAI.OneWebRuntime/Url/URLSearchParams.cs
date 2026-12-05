using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Url;

/// <summary>Behaviour of <c>URLSearchParams</c> (URL Standard §6.2) over <see cref="UrlSearchParamsData"/>.</summary>
public partial class URLSearchParams
{
    private UrlSearchParamsData _data = new();

    internal URLSearchParams(UrlSearchParamsData data)
        : this(default(InheritanceToken))
    {
        _data = data;
    }

    private partial void Construct(Union<IReadOnlyList<IReadOnlyList<string>>, IReadOnlyDictionary<string, string>, string> init)
    {
        _data = init.Index switch
        {
            1 => UrlSearchParamsData.FromPairs(init.As1()),
            2 => UrlSearchParamsData.FromRecord(init.As2()),
            _ => UrlSearchParamsData.FromString(init.As3()),
        };
    }

    /// <summary>The number of name-value pairs.</summary>
    public virtual partial uint Size => (uint)_data.Size;

    /// <summary>Appends a pair.</summary>
    public virtual partial void Append(string name, string value) => _data.Append(name, value);

    /// <summary>Removes every pair with the name (and, when given, the value).</summary>
    public virtual partial void Delete(string name, string? value) => _data.Delete(name, value);

    /// <summary>The first value for the name, or null.</summary>
    public virtual partial string? Get(string name) => _data.Get(name);

    /// <summary>Every value for the name, in order.</summary>
    public virtual partial IReadOnlyList<string> GetAll(string name) => _data.GetAll(name);

    /// <summary>Whether a pair with the name (and, when given, the value) exists.</summary>
    public virtual partial bool Has(string name, string? value) => _data.Has(name, value);

    /// <summary>Sets the first pair with the name and removes the others, or appends.</summary>
    public virtual partial void Set(string name, string value) => _data.Set(name, value);

    /// <summary>Sorts by name, keeping the order of equal names.</summary>
    public virtual partial void Sort() => _data.Sort();

    /// <summary>The application/x-www-form-urlencoded serialization.</summary>
    public override partial string ToString() => _data.ToString();

    /// <summary>Enumerates the live list: pairs added during enumeration are visited, as for the script iterator.</summary>
    public virtual partial IEnumerator<KeyValuePair<string, string>> GetEnumerator()
    {
        for (int i = 0; i < _data.List.Count; i++)
        {
            yield return _data.List[i];
        }
    }
}
