using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Base class of the generated C# classes for option bags and other data-only interfaces of a JavaScript package. Properties are kept
/// in a dictionary and become the script object's own properties when the record is passed in a call, so only the members the caller set
/// are present (TypeScript optional properties stay absent, not <c>undefined</c>).
/// </summary>
public abstract class JsRecord
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);

    /// <summary>The properties that were set, in the order they were first set.</summary>
    public IReadOnlyDictionary<string, object?> Values => _values;

    /// <summary>Reads a property; returns <c>default</c> when it was never set.</summary>
    protected T Get<T>(string name) => _values.TryGetValue(name, out object? v) && v is T t ? t : default!;

    /// <summary>Sets a property.</summary>
    protected void Set<T>(string name, T value) => _values[name] = value;
}
