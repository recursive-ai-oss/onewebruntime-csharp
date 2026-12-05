using System;
using System.Collections.Generic;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// Base class of the generated C# classes for option bags and other data-only interfaces of a JavaScript package. Properties are kept
/// in a dictionary and become the script object's own properties when the record is passed in a call, so only the members the caller set
/// are present (TypeScript optional properties stay absent, not <c>undefined</c>).
/// </summary>
public abstract class JsRecord : IJsRecord
{
    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private JsHandle _source;

    /// <inheritdoc />
    IReadOnlyDictionary<string, object?> IJsRecord.Properties => _values;

    /// <summary>Makes this record read and write the script object <paramref name="source"/> instead of its own dictionary (what a script result of a record type becomes).</summary>
    internal void Bind(JsHandle source) => _source = source;

    /// <summary>The script object this record stands for; empty for a record made in C#.</summary>
    internal JsHandle Source => _source;

    /// <summary>Reads a property: from the script object the record stands for, else what was set; <c>default</c> when it was never set.</summary>
    protected T Get<T>(string name) =>
        !_source.IsEmpty ? JsBridge.Get<T>(_source, name) : _values.TryGetValue(name, out object? v) && v is T t ? t : default!;

    /// <summary>Sets a property (on the script object the record stands for, when it has one).</summary>
    protected void Set<T>(string name, T value)
    {
        if (!_source.IsEmpty)
        {
            JsBridge.Set<T>(_source, name, value);
            return;
        }
        _values[name] = value;
    }
}

/// <summary>
/// Tells the runtime how to make each generated record class, so a script object that a member returns as a record type (an event's
/// <c>detail</c>, an options object a callee hands back) becomes an instance that reads the object's properties. The generator registers
/// every record class of a package from its module initializer.
/// </summary>
public static class JsRecordFactory
{
    /// <summary>Registers how to make a <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The record class.</typeparam>
    /// <param name="create">Makes an empty instance: <c>() =&gt; new MyRecord()</c>.</param>
    public static void Register<T>(Func<T> create)
        where T : JsRecord
    {
        ArgumentNullException.ThrowIfNull(create);
        RecordMaker<T>.Create = create;
    }
}

internal static class RecordMaker<T>
{
    public static Func<T>? Create;
}

/// <summary>
/// How a host reads the properties of a <see cref="JsRecord"/> when it passes one to a script call. Implemented explicitly so that a
/// generated property named like a member here is not hidden by it.
/// </summary>
public interface IJsRecord
{
    /// <summary>The properties that were set, in the order they were first set.</summary>
    IReadOnlyDictionary<string, object?> Properties { get; }
}
