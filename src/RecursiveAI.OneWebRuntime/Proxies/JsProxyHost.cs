using System;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// What a realm provides so generated proxies can reach the script objects behind them: property access, calls, construction, events and
/// the conversion of a script result to the C# type a member declares. Implementations marshal with the same rules as the web API
/// bindings, name the C# member and argument path in conversion errors, and rethrow a script exception as a .NET exception that keeps
/// the script stack.
/// </summary>
/// <remarks>
/// Threading: every method runs on the event-loop thread. <c>target</c> is the proxy, handle or platform object a member is called on;
/// a <c>moduleSpecifier</c> is the specifier the package was imported under in the realm's import map; a <c>path</c> is a dotted path inside
/// the module's exports.
/// </remarks>
public abstract class JsProxyHost
{
    /// <summary>Creates an instance of a class exported by a module (<c>new Export(...args)</c>).</summary>
    public abstract JsHandle Construct(string moduleSpecifier, string exportName, object?[] args);

    /// <summary>Reads a property of an object.</summary>
    public abstract object? GetProperty(object target, string name);

    /// <summary>Writes a property of an object.</summary>
    public abstract void SetProperty(object target, string name, object? value);

    /// <summary>Reads a static property of a class exported by a module.</summary>
    public abstract object? GetStatic(string moduleSpecifier, string exportName, string name);

    /// <summary>Writes a static property of a class exported by a module.</summary>
    public abstract void SetStatic(string moduleSpecifier, string exportName, string name, object? value);

    /// <summary>Reads a module export by dotted path.</summary>
    public abstract object? GetExport(string moduleSpecifier, string path);

    /// <summary>Writes a module export by dotted path (an export of a namespace object that allows it).</summary>
    public abstract void SetExport(string moduleSpecifier, string path, object? value);

    /// <summary>Reads an indexed or keyed element of an object.</summary>
    public abstract object? GetItem(object target, object key);

    /// <summary>Writes an indexed or keyed element of an object.</summary>
    public abstract void SetItem(object target, object key, object? value);

    /// <summary>Calls a method of an object.</summary>
    public abstract object? Invoke(object target, string name, object?[] args);

    /// <summary>Calls a method of an object whose result is a promise; completes when the promise settles and faults with the rejection.</summary>
    public abstract Task<object?> InvokeAsync(object target, string name, object?[] args);

    /// <summary>Calls a static method of a class exported by a module.</summary>
    public abstract object? InvokeStatic(string moduleSpecifier, string exportName, string name, object?[] args);

    /// <summary>Calls a static method whose result is a promise.</summary>
    public abstract Task<object?> InvokeStaticAsync(string moduleSpecifier, string exportName, string name, object?[] args);

    /// <summary>Calls a function exported by a module by dotted path.</summary>
    public abstract object? InvokeExport(string moduleSpecifier, string path, object?[] args);

    /// <summary>Calls a function exported by a module whose result is a promise.</summary>
    public abstract Task<object?> InvokeExportAsync(string moduleSpecifier, string path, object?[] args);

    /// <summary>Calls a function value.</summary>
    public abstract object? CallFunction(object target, object?[] args);

    /// <summary>Calls a function value whose result is a promise.</summary>
    public abstract Task<object?> CallFunctionAsync(object target, object?[] args);

    /// <summary>
    /// Subscribes a C# handler to a script event (DOM §2.7 <c>addEventListener</c> on the platform object <paramref name="target"/>). The handler gets
    /// the target as <c>sender</c> and the event as <typeparamref name="TArgs"/>: the platform <c>Event</c> object itself, or a generated
    /// proxy such as <see cref="CustomEvent{TDetail}"/> over the event's script wrapper. The same delegate removes it again.
    /// </summary>
    public abstract void AddListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler);

    /// <summary>Removes a handler added by <see cref="AddListener{TArgs}"/>; a handler that was never added is ignored.</summary>
    public abstract void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler);

    /// <summary>
    /// Converts a script result to the C# type a generated member declares. A script object becomes a proxy through
    /// <see cref="IJsProxyFactory{TSelf}"/>; a number, string, boolean, <c>bigint</c>, array, <c>Map</c>, <c>Promise</c> and union become
    /// their C# counterparts; a value that does not fit throws a <see cref="InvalidCastException"/> naming the member.
    /// </summary>
    public abstract T Convert<T>(object? raw);

    /// <summary>Makes the script value for a C# value the way a call argument is made: strings, numbers, platform objects, proxies, records, callbacks and unions.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The script value.</returns>
    /// <exception cref="NotSupportedException">This host has no realm, or the value has no script form.</exception>
    public virtual RecursiveAI.OneEcma.JsValue ToValue(object? value) => throw new NotSupportedException("This proxy host cannot make script values.");
}
