using System;
using System.Collections.Generic;
using Mut = RecursiveAI.OneHtml.Mutation;

namespace RecursiveAI.OneWebRuntime.Html;

/// <summary>Implements <c>CustomStateSet</c> (HTML 4.13.7): the names <c>:state(name)</c> matches on the element, a set in insertion order.</summary>
public partial class CustomStateSet
{
    private readonly Mut.CustomStateSet _states = null!;

    internal CustomStateSet(Mut.CustomStateSet states)
        : this()
    {
        _states = states;
    }

    /// <summary>Implements <c>size</c>.</summary>
    public virtual partial uint Size => (uint)_states.Count;

    /// <summary>Implements <c>has</c>.</summary>
    public virtual partial bool Has(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _states.Contains(value);
    }

    /// <summary>Implements the set's iteration: the states in insertion order.</summary>
    public virtual partial IEnumerable<string> Values() => _states;

    /// <summary>Implements <c>add</c>; the change is visible to selectors after the next commit.</summary>
    public virtual partial CustomStateSet Add(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _states.Add(value);
        return this;
    }

    /// <summary>Implements <c>delete</c>.</summary>
    public virtual partial bool Delete(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return _states.Remove(value);
    }

    /// <summary>Implements <c>clear</c>.</summary>
    public virtual partial void Clear() => _states.Clear();
}
