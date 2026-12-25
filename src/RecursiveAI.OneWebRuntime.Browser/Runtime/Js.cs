using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using RecursiveAI.OneWebRuntime.Dom;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace RecursiveAI.OneWebRuntime;

/// <summary>
/// What the generated members call: reading and writing page object members, calls, construction, and the conversions between the page's
/// values and C# values. One C# object exists per live page object (Web IDL: a platform object has one identity).
/// </summary>
/// <remarks>Event-loop thread only (the browser's one thread).</remarks>
internal static class Js
{
    private static readonly Dictionary<string, Func<PlatformObject>> s_factories = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<JSObject, PlatformObject> s_byProxy = [];
    private static readonly Dictionary<int, WeakReference<PlatformObject>> s_byId = [];
    private static int s_sinceSweep;

    // ---- registration and identity ----

    internal static void Register(string interfaceName, Func<PlatformObject> create) => s_factories[interfaceName] = create;

    internal static void AnnounceInterfaces() => Interop.SetKnown([.. s_factories.Keys]);

    /// <summary>The factory for a custom element tag name (a generated proxy class for an element of a JavaScript package); consulted before the interface chain.</summary>
    internal static Func<string, PlatformObject?>? ElementFactory { get; set; }

    /// <summary>
    /// The C# object for a page object: the one that already stands for it, or a new one of the most derived interface the runtime knows.
    /// The runtime's proxy for a page object is not guaranteed to be the same instance on every crossing, so identity is decided by the
    /// number the bridge gives each page object, not by the proxy.
    /// </summary>
    internal static PlatformObject Wrap(JSObject handle)
    {
        if (s_byProxy.TryGetValue(handle, out var known))
        {
            return known;
        }
        int id = Interop.IdOf(handle);
        if (s_byId.TryGetValue(id, out var weak) && weak.TryGetTarget(out var live))
        {
            s_byProxy.AddOrUpdate(handle, live);
            return live;
        }
        PlatformObject? made = null;
        if (ElementFactory is { } byTag && Interop.CustomTag(handle) is { } tag)
        {
            made = byTag(tag);
        }
        if (made is null)
        {
            string? name = Interop.TypeName(handle);
            if (name is null || !s_factories.TryGetValue(name, out var create))
            {
                throw new InvalidOperationException("The page object has no web platform interface this package knows (" + (name ?? "none") + ").");
            }
            made = create();
        }
        made.Attach(handle);
        s_byProxy.AddOrUpdate(handle, made);
        s_byId[id] = new WeakReference<PlatformObject>(made);
        if (++s_sinceSweep >= 4096)
        {
            Sweep();
        }
        return made;
    }

    private static void Sweep()
    {
        s_sinceSweep = 0;
        List<int>? dead = null;
        foreach (var kv in s_byId)
        {
            if (!kv.Value.TryGetTarget(out _))
            {
                (dead ??= []).Add(kv.Key);
            }
        }
        if (dead is not null)
        {
            foreach (int id in dead)
            {
                s_byId.Remove(id);
            }
        }
    }

    /// <summary>Binds a C# object that script construction just made (<c>new Event(...)</c>) to its page object, so later wraps find it.</summary>
    internal static void Bind(PlatformObject self, JSObject handle)
    {
        self.Attach(handle);
        s_byProxy.AddOrUpdate(handle, self);
        s_byId[Interop.IdOf(handle)] = new WeakReference<PlatformObject>(self);
    }

    internal static JSObject Global(string name) => Interop.Global(name);

    // ---- results ----

    internal static string ToStr(object? raw) => raw as string ?? string.Empty;

    internal static string? ToStringOrNull(object? raw) => raw as string;

    internal static bool ToBool(object? raw) => raw is bool b && b;

    internal static bool? ToBoolOrNull(object? raw) => raw is bool b ? b : null;

    internal static double ToDouble(object? raw) => ToDoubleOrNull(raw) ?? 0;

    internal static double? ToDoubleOrNull(object? raw) => raw switch
    {
        double d => d,
        int i => i,
        long l => l,
        float f => f,
        short s => s,
        byte b => b,
        uint u => u,
        _ => null,
    };

    /// <summary>A union of two interfaces, the one the page's object is (Web IDL 3.2.24: a platform object converts to the member whose interface it implements).</summary>
    internal static Union<T1, T2>? ToUnion<T1, T2>(object? raw)
        where T1 : class
        where T2 : class
    {
        if (raw is not JSObject handle)
        {
            return null;
        }

        PlatformObject wrapped = Wrap(handle);
        return wrapped switch
        {
            T1 first => new Union<T1, T2>(first),
            T2 second => new Union<T1, T2>(second),
            _ => throw new InvalidCastException("The page returned a " + wrapped.GetType().Name + ", which is neither " + typeof(T1).Name + " nor " + typeof(T2).Name + "."),
        };
    }

    /// <summary>A union of an interface and a string, the page's value being a string or the platform object (Web IDL 3.2.24).</summary>
    internal static Union<T, string> ToObjectOrString<T>(object? raw)
        where T : PlatformObject =>
        raw is string text ? new Union<T, string>(text) : ToObjectNotNull<T>(raw) is { } obj ? new Union<T, string>(obj) : throw new InvalidCastException("The page returned no value.");

    /// <summary>A union of a string and an interface, the page's value being a string or the platform object (Web IDL 3.2.24).</summary>
    internal static Union<string, T> ToStringOrObject<T>(object? raw)
        where T : PlatformObject =>
        raw is string text ? new Union<string, T>(text) : ToObjectNotNull<T>(raw) is { } obj ? new Union<string, T>(obj) : throw new InvalidCastException("The page returned no value.");

    /// <summary>The key and value pairs of a pair iterator whose keys are strings, each value converted by <paramref name="convert"/>, read at the call.</summary>
    internal static IEnumerator<KeyValuePair<string, TValue>> EnumerateEntries<TValue>(PlatformObject self, Func<object?, TValue> convert)
    {
        object?[] flat = Interop.IterateEntries(H(self));
        var pairs = new List<KeyValuePair<string, TValue>>(flat.Length / 2);
        for (int i = 0; i + 1 < flat.Length; i += 2)
        {
            pairs.Add(new((string)flat[i]!, convert(flat[i + 1])));
        }

        return pairs.GetEnumerator();
    }

    /// <summary>The bytes of a typed array or buffer the page holds, as a copy (the page's memory is not shared with managed code).</summary>
    internal static Union<Memory<byte>, Memory<Half>> ToByteUnion(object? raw) =>
        raw is JSObject handle ? new Union<Memory<byte>, Memory<Half>>(new Memory<byte>(Interop.BytesOf(handle))) : throw new InvalidCastException("The page returned no buffer.");

    internal static object? ToAny(object? raw) => raw is JSObject o ? Wrap(o) : raw;

    internal static T? ToObject<T>(object? raw)
        where T : PlatformObject
    {
        if (raw is not JSObject o)
        {
            return null;
        }
        PlatformObject wrapped = Wrap(o);
        return wrapped as T ?? Narrow<T>(o, wrapped);
    }

    // The page object is of an ancestor of the interface the member declares: the page's browser does not implement the more specific
    // interface (a style declaration is a CSSStyleDeclaration where the spec says CSSStyleProperties). The object is given the declared interface's
    // C# class, which only adds members that read the same page object.
    private static T Narrow<T>(JSObject handle, PlatformObject current)
        where T : PlatformObject
    {
        if (s_factories.TryGetValue(typeof(T).Name, out var create) && create() is T narrowed && current.GetType().IsAssignableFrom(typeof(T)))
        {
            Bind(narrowed, handle);
            return narrowed;
        }
        throw new InvalidCastException("The page object is a " + current.GetType().Name + ", not a " + typeof(T).Name + ".");
    }

    internal static T ToObjectNotNull<T>(object? raw)
        where T : PlatformObject => ToObject<T>(raw) ?? throw new InvalidOperationException("The page returned null where " + typeof(T).Name + " is not nullable.");

    internal static IReadOnlyList<T> ToList<T>(JSObject[] items)
        where T : PlatformObject
    {
        var list = new T[items.Length];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = Wrap(items[i]) as T ?? throw new InvalidCastException("A list item is not a " + typeof(T).Name + ".");
        }
        return list;
    }

    internal static async Task<T> Then<T>(Task<object?> task, Func<object?, T> convert) => convert(await task.ConfigureAwait(true));

    // ---- calls ----

    private static JSObject H(PlatformObject o) => o.Handle;

    internal static object? Get(PlatformObject self, string name)
    {
        try
        {
            return Interop.Get(H(self), name);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static object? Get(JSObject target, string name)
    {
        try
        {
            return Interop.Get(target, name);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<string> GetStrings(PlatformObject self, string name)
    {
        try
        {
            return Interop.GetStrings(H(self), name);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<string> GetStrings(JSObject target, string name)
    {
        try
        {
            return Interop.GetStrings(target, name);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<T> GetObjects<T>(PlatformObject self, string name)
        where T : PlatformObject => GetObjects<T>(H(self), name);

    internal static IReadOnlyList<T> GetObjects<T>(JSObject target, string name)
        where T : PlatformObject
    {
        try
        {
            return ToList<T>(Interop.GetObjects(target, name));
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static void Set(PlatformObject self, string name, object? value)
    {
        try
        {
            Interop.Set(H(self), name, value);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static void Set(JSObject target, string name, object? value)
    {
        try
        {
            Interop.Set(target, name, value);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static object? Invoke(PlatformObject self, string name, object?[] args)
    {
        try
        {
            return Interop.Invoke(H(self), name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static object? Invoke(JSObject target, string name, object?[] args)
    {
        try
        {
            return Interop.Invoke(target, name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static void InvokeVoid(PlatformObject self, string name, object?[] args)
    {
        try
        {
            Interop.InvokeVoid(H(self), name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static void InvokeVoid(JSObject target, string name, object?[] args)
    {
        try
        {
            Interop.InvokeVoid(target, name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<string> InvokeStrings(PlatformObject self, string name, object?[] args)
    {
        try
        {
            return Interop.InvokeStrings(H(self), name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<string> InvokeStrings(JSObject target, string name, object?[] args)
    {
        try
        {
            return Interop.InvokeStrings(target, name, args);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static IReadOnlyList<T> InvokeObjects<T>(PlatformObject self, string name, object?[] args)
        where T : PlatformObject => InvokeObjects<T>(H(self), name, args);

    internal static IReadOnlyList<T> InvokeObjects<T>(JSObject target, string name, object?[] args)
        where T : PlatformObject
    {
        try
        {
            return ToList<T>(Interop.InvokeObjects(target, name, args));
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    /// <summary>The values of the page object's iterator (Web IDL 3.7.10), read at the call.</summary>
    internal static IEnumerator<string> EnumerateStrings(PlatformObject self) => ((IEnumerable<string>)Interop.IterateStrings(H(self))).GetEnumerator();

    /// <summary>The platform objects of the page object's iterator, read at the call.</summary>
    internal static IEnumerator<T> EnumerateObjects<T>(PlatformObject self)
        where T : PlatformObject => ToList<T>(Interop.IterateObjects(H(self))).GetEnumerator();

    /// <summary>The key and value pairs of a pair iterator over strings, read at the call.</summary>
    internal static IEnumerator<KeyValuePair<string, string>> EnumerateStringPairs(PlatformObject self)
    {
        string[] flat = Interop.IteratePairs(H(self));
        var pairs = new List<KeyValuePair<string, string>>(flat.Length / 2);
        for (int i = 0; i + 1 < flat.Length; i += 2)
        {
            pairs.Add(new(flat[i], flat[i + 1]));
        }

        return pairs.GetEnumerator();
    }

    internal static Task<object?> InvokeAsync(PlatformObject self, string name, object?[] args) => InvokeAsync(H(self), name, args);

    internal static async Task<object?> InvokeAsync(JSObject target, string name, object?[] args)
    {
        try
        {
            return await Interop.InvokeAsync(target, name, args).ConfigureAwait(true);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    internal static Task InvokeVoidAsync(PlatformObject self, string name, object?[] args) => InvokeVoidAsync(H(self), name, args);

    internal static async Task InvokeVoidAsync(JSObject target, string name, object?[] args)
    {
        try
        {
            await Interop.InvokeVoidAsync(target, name, args).ConfigureAwait(true);
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    /// <summary>The generated constructor body: makes the page object by script construction and binds it to <paramref name="self"/>.</summary>
    internal static void Construct(PlatformObject self, string interfaceName, object?[] args)
    {
        try
        {
            Bind(self, Interop.Construct(interfaceName, args));
        }
        catch (JSException e) when (PageErrors.Map(e) is { } dom)
        {
            throw dom;
        }
    }

    // ---- arguments ----

    /// <summary>
    /// The page value for a C# argument: platform objects become their page objects, a union its held value, a dictionary a plain object,
    /// numbers doubles (Web IDL numeric types are all ECMAScript numbers), and the callback delegates of the web API page functions that call back.
    /// </summary>
    internal static object? Arg(object? value)
    {
        switch (value)
        {
            case null:
            case string:
            case bool:
            case double:
            case int:
            case JSObject:
                return value;
            case PlatformObject p:
                return p.Handle;
            case IUnionValue u:
                return Arg(u.Value);
            case IJsDictionary d:
                var bag = new JsBag();
                d.WriteTo(bag);
                return bag.Object;
            case float f:
                return (double)f;
            case long l:
                return (double)l;
            case ulong ul:
                return (double)ul;
            case uint ui:
                return (double)ui;
            case short s:
                return (double)s;
            case ushort us:
                return (double)us;
            case byte b:
                return (double)b;
            case sbyte sb:
                return (double)sb;
            case Dom.Function fn:
                return Callbacks.Make(a => Arg(fn(a)));
            case Dom.VoidFunction vf:
                return Callbacks.Make(_ => vf());
            case Html.FrameRequestCallback frc:
                return Callbacks.Make(a => frc(ToDouble(a.Length > 0 ? a[0] : null)));
            case Dom.EventListener el:
                return Callbacks.ForListener(el);
            default:
                throw new NotSupportedException("A " + value.GetType().Name + " cannot be passed to the page.");
        }
    }

    // What the generated callback adapters use: the page function for a delegate, and the page's arguments read for it.
    internal static JSObject Callback(Action<object?[]> call) => Callbacks.Make(call);

    internal static JSObject Callback(Func<object?[], object?> call) => Callbacks.Make(call);

    internal static object? At(object?[] args, int index) => index < args.Length ? args[index] : null;

    internal static object?[] Rest(object?[] args, int from)
    {
        var rest = new object?[Math.Max(0, args.Length - from)];
        for (int i = 0; i < rest.Length; i++)
        {
            rest[i] = ToAny(args[from + i]);
        }
        return rest;
    }

    // An array inside the arguments arrives as a managed array or as the page's object, by what it holds.
    private static object?[] Items(object? raw) => raw switch
    {
        object?[] items => items,
        JSObject array => Interop.ToAnyArray(array),
        _ => [],
    };

    internal static IReadOnlyList<T> ToObjects<T>(object? raw)
        where T : PlatformObject
    {
        object?[] items = Items(raw);
        var list = new T[items.Length];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = ToObjectNotNull<T>(items[i]);
        }
        return list;
    }

    internal static IReadOnlyList<string> ToStringList(object? raw)
    {
        object?[] items = Items(raw);
        var list = new string[items.Length];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = ToStr(items[i]);
        }
        return list;
    }

    /// <summary>A JavaScript array of the converted items, for an argument typed as a sequence.</summary>
    internal static object? ArgList<T>(IReadOnlyList<T>? items)
    {
        if (items is null)
        {
            return null;
        }
        var converted = new object?[items.Count];
        for (int i = 0; i < converted.Length; i++)
        {
            converted[i] = Arg(items[i]);
        }
        return Interop.ArrayOf(converted);
    }

    /// <summary>The fixed arguments followed by the items of a variadic parameter (Web IDL §3.2.5: a rest argument is the remaining arguments).</summary>
    internal static object?[] ArgsWithRest<T>(object?[] fixedArgs, IReadOnlyList<T> rest)
    {
        var all = new object?[fixedArgs.Length + rest.Count];
        fixedArgs.CopyTo(all, 0);
        for (int i = 0; i < rest.Count; i++)
        {
            all[fixedArgs.Length + i] = Arg(rest[i]);
        }
        return all;
    }
}
