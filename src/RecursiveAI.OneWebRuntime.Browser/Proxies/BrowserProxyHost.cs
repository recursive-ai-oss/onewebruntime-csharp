using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Proxies;

/// <summary>
/// What the generated proxies call into when they run over the page: every member is a property read, write or call on the page's own object
/// (typed proxies are thin: the page does the work and the argument and result conversions are the page's).
/// </summary>
/// <remarks>
/// Module-level members (a module's exports, statics, constructing a class) work on modules the program imported first with
/// <see cref="BrowserWeb.ImportModuleAsync"/>; the page cannot import synchronously. A delegate passed to the page runs when the page calls it
/// and its result is not returned to the page (the page sees <c>undefined</c>). Event-handler delegates need no result.
/// </remarks>
internal sealed class BrowserProxyHost : JsProxyHost
{
    internal static readonly BrowserProxyHost Instance = new();

    private readonly Dictionary<string, JSObject> _modules = new(StringComparer.Ordinal);
    private readonly List<(object Target, string Name, Delegate Handler, JSObject Function)> _listeners = [];

    internal void AddModule(string specifier, JSObject module) => _modules[specifier] = module;

    // ---- targets and values ----

    private static JSObject ObjectOf(object target) => target switch
    {
        PlatformObject p => p.Handle,
        JsProxy proxy => proxy.Handle.Object ?? throw new InvalidOperationException("The proxy has no page object."),
        JsRecord { Source.IsEmpty: false } record => record.Source.Object!,
        JsHandle { IsEmpty: false } h => h.Object!,
        JsValue { Raw: JSObject o } => o,
        JSObject o => o,
        _ => throw new ArgumentException("A proxy call needs a platform object, a proxy or a handle as its target; got " + target.GetType().FullName + ".", nameof(target)),
    };

    private JSObject Module(string specifier) =>
        _modules.TryGetValue(specifier, out var module)
            ? module
            : throw new InvalidOperationException("The module '" + specifier + "' is not loaded: await BrowserWeb.ImportModuleAsync(\"" + specifier + "\") before using its members.");

    // The object a dotted path ends in and the last name, so a call keeps the right receiver.
    private (JSObject Parent, string Last) Walk(string specifier, string path)
    {
        JSObject current = Module(specifier);
        string[] parts = path.Split('.');
        for (int i = 0; i < parts.Length - 1; i++)
        {
            current = PageCalls.Get(current, parts[i]) as JSObject ?? throw new InvalidOperationException("'" + parts[i] + "' in '" + path + "' is not an object.");
        }
        return (current, parts[^1]);
    }

    private JSObject Export(string specifier, string exportName) => PageCalls.Get(Module(specifier), exportName) as JSObject ?? throw new InvalidOperationException("The module '" + specifier + "' has no export '" + exportName + "' that is an object.");

    internal object? ToJs(object? value)
    {
        switch (value)
        {
            case JsValue v:
                return v.Raw;
            case JsProxy proxy:
                return proxy.Handle.Object;
            case JsHandle h:
                return h.Object;
            case JsRecord { Source.IsEmpty: false } bound:
                return bound.Source.Object;
            case IJsRecord record:
                var bag = new JsBag();
                foreach (KeyValuePair<string, object?> kv in record.Properties)
                {
                    bag.Set(kv.Key, ToJs(kv.Value));
                }
                return bag.Object;
            // ECMA-262 21.4 Date: a time value in milliseconds since the epoch, so the same instant. A DateTime of kind Unspecified is read as local time, as DateTimeOffset's constructor does.
            case DateTimeOffset moment:
                return Interop.Construct("Date", [(double)moment.ToUnixTimeMilliseconds()]);
            case DateTime moment:
                return Interop.Construct("Date", [(double)new DateTimeOffset(moment).ToUnixTimeMilliseconds()]);
            case IUnionValue union:
                return ToJs(union.Value);
            case ProxyCallback callback:
                return Callbacks.Make(args =>
                {
                    // Every argument the page passes reaches the delegate (a library callback such as (d, i, nodes) has three), and the delegate's result goes back.
                    var values = new JsValue[args.Length];
                    for (int i = 0; i < values.Length; i++)
                    {
                        values[i] = new JsValue(args[i]);
                    }
                    return ToJsResult(callback.Invoke(this, values));
                });
            // A delegate the proxy generator registered a wrapper for (JsConversions.Action<T>() and the like) is a page function, as it is for the engine.
            case Delegate d when DelegateCallbacks.TryWrap(d) is { } wrapped:
                return ToJs(wrapped);
            case Delegate d:
                throw new NotSupportedException("A C# delegate (" + d.GetType().Name + ") cannot be passed to the page by a proxy unless the generated member wraps it (ProxyCallback); subscribe with the generated event instead.");
            // A TypeScript Record<string, unknown> made in C#, and a dictionary: the entries become the object's own properties.
            case IReadOnlyDictionary<string, JsValue> entries:
                var bagObject = new JsBag();
                foreach (KeyValuePair<string, JsValue> kv in entries)
                {
                    bagObject.Set(kv.Key, ToJs(kv.Value));
                }
                return bagObject.Object;
            case System.Collections.IDictionary map:
                var mapObject = new JsBag();
                foreach (System.Collections.DictionaryEntry entry in map)
                {
                    mapObject.Set((string)entry.Key, ToJs(entry.Value));
                }
                return mapObject.Object;
            case System.Collections.IEnumerable items when value is not string:
                var list = new List<object?>();
                foreach (object? item in items)
                {
                    list.Add(ToJs(item));
                }
                return Interop.ArrayOf([.. list]);
            default:
                return Js.Arg(value);
        }
    }

    // A delegate's result: a task becomes the promise the page awaits, a value what a call argument would.
    private object? ToJsResult(object? result) => result switch
    {
        Task<object?> task => ToJsAfter(task),
        _ => ToJs(result),
    };

    private async Task<object?> ToJsAfter(Task<object?> task) => ToJs(await task.ConfigureAwait(true));

    // The arguments of a call: a rest argument contributes its items one by one (Web IDL 3.2.5; TypeScript rest parameters).
    private object?[] ToJs(object?[] args)
    {
        var converted = new List<object?>(args.Length);
        foreach (object? a in args)
        {
            if (a is JsRest rest)
            {
                if (rest.Items is System.Collections.IEnumerable items)
                {
                    foreach (object? item in items)
                    {
                        converted.Add(ToJs(item));
                    }
                }
                continue;
            }
            converted.Add(ToJs(a));
        }
        return [.. converted];
    }

    // ---- JsProxyHost ----

    public override JsHandle Construct(string moduleSpecifier, string exportName, object?[] args) =>
        new(PageCalls.ConstructWith(Export(moduleSpecifier, exportName), ToJs(args)));

    public override object? GetProperty(object target, string name) => PageCalls.Get(ObjectOf(target), name);

    public override void SetProperty(object target, string name, object? value) => PageCalls.Set(ObjectOf(target), name, ToJs(value));

    public override object? GetStatic(string moduleSpecifier, string exportName, string name) => PageCalls.Get(Export(moduleSpecifier, exportName), name);

    public override void SetStatic(string moduleSpecifier, string exportName, string name, object? value) => PageCalls.Set(Export(moduleSpecifier, exportName), name, ToJs(value));

    public override object? GetExport(string moduleSpecifier, string path)
    {
        var (parent, last) = Walk(moduleSpecifier, path);
        return PageCalls.Get(parent, last);
    }

    public override void SetExport(string moduleSpecifier, string path, object? value)
    {
        var (parent, last) = Walk(moduleSpecifier, path);
        PageCalls.Set(parent, last, ToJs(value));
    }

    public override object? GetItem(object target, object key) => PageCalls.Get(ObjectOf(target), System.Convert.ToString(key, System.Globalization.CultureInfo.InvariantCulture) ?? throw new ArgumentNullException(nameof(key)));

    public override void SetItem(object target, object key, object? value) => PageCalls.Set(ObjectOf(target), System.Convert.ToString(key, System.Globalization.CultureInfo.InvariantCulture) ?? throw new ArgumentNullException(nameof(key)), ToJs(value));

    public override object? Invoke(object target, string name, object?[] args) => PageCalls.Invoke(ObjectOf(target), name, ToJs(args));

    public override Task<object?> InvokeAsync(object target, string name, object?[] args) => PageCalls.InvokeAsync(ObjectOf(target), name, ToJs(args));

    public override object? InvokeStatic(string moduleSpecifier, string exportName, string name, object?[] args) => PageCalls.Invoke(Export(moduleSpecifier, exportName), name, ToJs(args));

    public override Task<object?> InvokeStaticAsync(string moduleSpecifier, string exportName, string name, object?[] args) => PageCalls.InvokeAsync(Export(moduleSpecifier, exportName), name, ToJs(args));

    public override object? InvokeExport(string moduleSpecifier, string path, object?[] args)
    {
        var (parent, last) = Walk(moduleSpecifier, path);
        return PageCalls.Invoke(parent, last, ToJs(args));
    }

    public override Task<object?> InvokeExportAsync(string moduleSpecifier, string path, object?[] args)
    {
        var (parent, last) = Walk(moduleSpecifier, path);
        return PageCalls.InvokeAsync(parent, last, ToJs(args));
    }

    public override object? CallFunction(object target, object?[] args) => PageCalls.Call(ObjectOf(target), ToJs(args));

    public override async Task<object?> CallFunctionAsync(object target, object?[] args) => await PageCalls.CallAsync(ObjectOf(target), ToJs(args)).ConfigureAwait(true);

    public override void AddListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        JSObject page = ObjectOf(target);
        // DOM §2.7: the same function with the same type and capture is one registration, so a handler added twice is added once.
        foreach (var l in _listeners)
        {
            if (ReferenceEquals(l.Target, target) && l.Name == eventName && l.Handler.Equals(handler))
            {
                return;
            }
        }
        JSObject function = Callbacks.Make(args => handler(target, EventArgs<TArgs>(args[0])));
        _listeners.Add((target, eventName, handler, function));
        Interop.InvokeVoid(page, "addEventListener", [eventName, function]);
    }

    public override void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        for (int i = 0; i < _listeners.Count; i++)
        {
            var l = _listeners[i];
            if (ReferenceEquals(l.Target, target) && l.Name == eventName && l.Handler.Equals(handler))
            {
                _listeners.RemoveAt(i);
                Interop.InvokeVoid(ObjectOf(target), "removeEventListener", [eventName, l.Function]);
                return;
            }
        }
    }

    private static TArgs EventArgs<TArgs>(object? raw)
    {
        if (raw is not JSObject page)
        {
            throw new InvalidOperationException("The page called an event listener without an event.");
        }
        if (typeof(PlatformObject).IsAssignableFrom(typeof(TArgs)))
        {
            return (TArgs)(object)Js.Wrap(page);
        }
        return EventArgsFactory<TArgs>.Create is { } create
            ? create(new JsHandle(page))
            : throw new NotSupportedException("No event argument type is registered for " + typeof(TArgs).Name + ".");
    }

    public override RecursiveAI.OneEcma.JsValue ToValue(object? value) => new(ToJs(value));

    public override T Convert<T>(object? raw)
    {
        if (raw is JsValue wrapped)
        {
            raw = wrapped.Raw;
        }
        Type t = typeof(T);
        if (t == typeof(JsValue))
        {
            return (T)(object)new JsValue(raw);
        }
        if (t == typeof(object))
        {
            return (T)raw!;
        }
        Type? inner = Nullable.GetUnderlyingType(t);
        if (inner is not null && raw is null)
        {
            return default!;
        }
        Type core = inner ?? t;
        if (core == typeof(string))
        {
            return (T)(object)(raw as string ?? (raw is null ? null! : System.Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)!));
        }
        if (core == typeof(bool))
        {
            return (T)(object)(raw is true);
        }
        if (core == typeof(double))
        {
            return (T)(object)Js.ToDouble(raw);
        }
        if (core == typeof(float))
        {
            return (T)(object)(float)Js.ToDouble(raw);
        }
        if (core == typeof(int))
        {
            return (T)(object)(int)Js.ToDouble(raw);
        }
        if (core == typeof(long))
        {
            return (T)(object)(long)Js.ToDouble(raw);
        }
        if (core == typeof(uint))
        {
            return (T)(object)(uint)Js.ToDouble(raw);
        }
        if (core == typeof(short))
        {
            return (T)(object)(short)Js.ToDouble(raw);
        }
        if (core == typeof(byte))
        {
            return (T)(object)(byte)Js.ToDouble(raw);
        }
        if (core.IsAssignableTo(typeof(Task)))
        {
            // A page promise reaches C# as a Task<object?> when the runtime marshals it as a value, or as a page object when it was read as one.
            Task<object?> pending = raw switch
            {
                Task<object?> task => task,
                JSObject promise => Interop.AsTask(promise),
                _ => throw new InvalidCastException("The page value is not a promise and cannot be a " + t.Name + "."),
            };
            if (t == typeof(Task))
            {
                return (T)(object)AwaitVoid(pending);
            }
            if (t == typeof(Task<bool>))
            {
                return (T)(object)Await<bool>(pending);
            }
            if (t == typeof(Task<double>))
            {
                return (T)(object)Await<double>(pending);
            }
            if (t == typeof(Task<string>))
            {
                return (T)(object)Await<string>(pending);
            }
            if (t == typeof(Task<JsValue>))
            {
                return (T)(object)Await<JsValue>(pending);
            }
            if (t == typeof(Task<object>))
            {
                return (T)(object)Await<object>(pending);
            }
            throw new NotSupportedException("A promise cannot be converted to " + t.Name + " by the browser backend.");
        }
        // A value tuple the generated code registered, and the built-in list types the engine converts without a registration: a script array, element by element.
        if (TupleMaker<T>.Create is { } makeTuple)
        {
            return ItemsOf(raw) is { } tupleItems ? makeTuple(this, tupleItems) : default!;
        }
        if (t == typeof(IReadOnlyList<string>))
        {
            return (T)(object)ListOf<string>(raw)!;
        }
        if (t == typeof(IReadOnlyList<double>))
        {
            return (T)(object)ListOf<double>(raw)!;
        }
        if (t == typeof(IReadOnlyList<bool>))
        {
            return (T)(object)ListOf<bool>(raw)!;
        }
        if (t == typeof(IReadOnlyList<JsValue>))
        {
            return (T)(object)ListOf<JsValue>(raw)!;
        }
        if (t == typeof(IReadOnlyList<Dom.Element>))
        {
            return (T)(object)ListOf<Dom.Element>(raw)!;
        }
        if (t == typeof(IReadOnlyList<Html.HTMLElement>))
        {
            return (T)(object)ListOf<Html.HTMLElement>(raw)!;
        }
        if (t == typeof(IReadOnlyList<Dom.Node>))
        {
            return (T)(object)ListOf<Dom.Node>(raw)!;
        }
        // The runtime marshals a script array read as an untyped value as a managed array of its items.
        if (raw is object?[] array && ListMaker<T>.Create is { } makeFromArray)
        {
            var items = new JsValue[array.Length];
            for (int i = 0; i < items.Length; i++)
            {
                items[i] = new JsValue(array[i]);
            }
            return makeFromArray(this, items);
        }
        // The runtime hands a script Date back as a .NET DateTime (an instant, kind UTC); an Invalid Date arrives as null or an out-of-range value, which the object path below reports.
        if (raw is DateTime instantValue && (core == typeof(DateTimeOffset) || core == typeof(DateTime)))
        {
            DateTimeOffset instantOffset = new(instantValue.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(instantValue, DateTimeKind.Utc) : instantValue);
            return core == typeof(DateTime) ? (T)(object)instantOffset.UtcDateTime : (T)(object)instantOffset;
        }
        if (raw is not JSObject page)
        {
            if (raw is null && !core.IsValueType)
            {
                return default!;
            }
            throw new InvalidCastException("The page value (" + (raw?.GetType().Name ?? "null") + ") is not an object and cannot be a " + t.Name + ".");
        }
        if (core == typeof(DateTimeOffset) || core == typeof(DateTime))
        {
            double ms = Js.ToDouble(PageCalls.Invoke(page, "getTime", []));
            if (double.IsNaN(ms))
            {
                return inner is not null ? default! : throw new InvalidOperationException("The page value is an Invalid Date, which has no " + core.Name + "; read it as a nullable type or a JsValue.");
            }

            // The .NET range is years 1 to 9999; a Date reaches further (+-8.64e15 ms), so a value outside it is a typed error, not a wrapped one.
            if (ms < -62135596800000d || ms > 253402300799999d)
            {
                throw new InvalidCastException("The Date " + ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms is outside the years 1 to 9999 that " + core.Name + " holds.");
            }

            DateTimeOffset instant = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
            return core == typeof(DateTime) ? (T)(object)instant.UtcDateTime : (T)(object)instant;
        }
        if (typeof(PlatformObject).IsAssignableFrom(core))
        {
            return Js.Wrap(page) is T platform ? platform : throw new InvalidCastException("The page object is a " + Js.Wrap(page).GetType().Name + ", not a " + t.Name + ".");
        }
        if (ProxyMaker<T>.Create is { } makeProxy)
        {
            return makeProxy(new JsHandle(page));
        }
        if (RecordMaker<T>.Create is { } makeRecord)
        {
            T record = makeRecord();
            ((JsRecord)(object)record!).Bind(new JsHandle(page));
            return record;
        }
        if (DelegateMaker<T>.Create is { } makeDelegate)
        {
            return makeDelegate(new JsHandle(page));
        }
        if (ListMaker<T>.Create is { } makeList)
        {
            object?[] items = Interop.ToAnyArray(page);
            var values = new JsValue[items.Length];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = new JsValue(items[i]);
            }
            return makeList(this, values);
        }
        if (DictionaryMaker<T>.Create is { } makeMap)
        {
            string[] keys = Interop.Keys(page);
            var entries = new KeyValuePair<string, JsValue>[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                entries[i] = new(keys[i], new JsValue(PageCalls.Get(page, keys[i])));
            }
            return makeMap(this, entries);
        }
        throw new NotSupportedException("A page value cannot be converted to " + t.Name + " by the browser backend.");
    }

    // The items of a script array, however the runtime handed it over (a managed array of its items, or the array object itself); null for null or undefined.
    private static JsValue[]? ItemsOf(object? raw)
    {
        object?[]? items = raw switch
        {
            null => null,
            object?[] array => array,
            JSObject page when Interop.IsArray(page) => Interop.ToAnyArray(page),
            _ => throw new InvalidCastException("The page value (" + raw.GetType().Name + ") is not an array."),
        };
        if (items is null)
        {
            return null;
        }
        var values = new JsValue[items.Length];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = new JsValue(items[i]);
        }
        return values;
    }

    private TItem[]? ListOf<TItem>(object? raw)
    {
        JsValue[]? items = ItemsOf(raw);
        if (items is null)
        {
            return null;
        }
        var list = new TItem[items.Length];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = Convert<TItem>(items[i]);
        }
        return list;
    }

    private static async Task AwaitVoid(Task<object?> pending) => _ = await pending.ConfigureAwait(true);

    private async Task<TResult> Await<TResult>(Task<object?> pending) => Convert<TResult>(await pending.ConfigureAwait(true));
}
