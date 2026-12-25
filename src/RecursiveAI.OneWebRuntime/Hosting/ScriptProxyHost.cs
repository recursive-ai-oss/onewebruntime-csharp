using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading.Tasks;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Html;
using RecursiveAI.OneWebRuntime.Proxies;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// The realm side of the generated typed proxies for one script environment: reads and writes properties, calls methods and subscribes C#
/// handlers on the script objects behind the proxies, over the same wrappers the web API bindings use. Created by
/// <see cref="ScriptingContext"/>; proxies reach it through <see cref="JsBridge.Host"/>.
/// </summary>
/// <remarks>
/// <para><b>Threading.</b> Every member runs on the event-loop thread. Each call into script is a script entry in the sense of HTML
/// "clean up after running script": when the outermost entry returns, the microtask checkpoint runs, so a property set from C# has had
/// its promise jobs (a Lit element's scheduled update, say) finished when the call returns.</para>
/// <para><b>Arguments.</b> <c>null</c> is <c>undefined</c> in a call (an omitted optional argument) and <c>null</c> when a property is set.
/// Strings, numbers, booleans, <c>BigInteger</c>, platform objects, proxies, <see cref="JsValue"/>, <see cref="IJsRecord"/> records
/// (plain objects), <see cref="IUnionValue"/> unions, <see cref="JsRest"/> spreads and non-generic enumerations (arrays) are marshalled.</para>
/// <para><b>Results.</b> <see cref="Convert{T}"/> maps a result to <c>string</c>, <c>double</c>, <c>int</c>, <c>long</c>, <c>bool</c>,
/// <c>BigInteger</c>, nullable forms of those, <see cref="JsValue"/>, <c>object</c> (string, double, bool, <c>BigInteger</c>, the platform
/// object or the <see cref="JsValue"/>), any platform object type, <c>IReadOnlyList</c> of those, and <c>Task</c>/<c>Task&lt;T&gt;</c> for them.
/// Other types, and members that take or return C# delegates, throw <see cref="NotSupportedException"/> naming the type. Module-level
/// members (constructing exports, module functions, statics) are not available until module namespaces are reachable from C#.</para>
/// </remarks>
internal sealed class ScriptProxyHost(ScriptingContext context) : JsProxyHost
{
    private readonly List<(object Target, string Name, Delegate Handler, EventListener Listener)> _listeners = [];

    private WebRealm Realm => context.Realm;

    private JsRealm Js => context.Realm.Js;

    // ---- targets and values ----

    private JsValue ValueOf(object target) => target switch
    {
        PlatformObject p => Realm.Wrap(p),
        JsProxy proxy => proxy.Handle.Value,
        JsRecord { Source: { } source } => source.Value,
        JsHandle h => h.Value,
        JsValue v => v,
        _ => throw new ArgumentException("A proxy call needs a platform object, a proxy or a handle as its target; got " + target.GetType().FullName + ".", nameof(target)),
    };

    private JsObject ObjectOf(object target, string member)
    {
        JsValue v = ValueOf(target);
        return v.AsObject ?? throw new InvalidOperationException(member + ": the target is not a script object (" + Js.Describe(v) + ").");
    }

    private JsValue ToJs(object? value, bool forCall)
    {
        switch (value)
        {
            case null: return forCall ? JsValue.Undefined : JsValue.Null;
            case JsValue v: return v;
            case string s: return JsValue.FromString(s);
            case bool b: return JsValue.FromBoolean(b);
            case double d: return JsValue.FromNumber(d);
            case int i: return JsValue.FromNumber(i);
            case long l: return JsValue.FromNumber(l);
            case float f: return JsValue.FromNumber(f);
            case BigInteger big: return JsValue.FromBigInt(big);
            // ECMA-262 Date: a time value in milliseconds since the epoch. A DateTime of kind Unspecified is read as local time, as DateTimeOffset's constructor does.
            case DateTimeOffset moment: return ScriptValues.NewDate(Realm, moment.ToUnixTimeMilliseconds());
            case DateTime moment: return ScriptValues.NewDate(Realm, new DateTimeOffset(moment).ToUnixTimeMilliseconds());
            case PlatformObject p: return Realm.Wrap(p);
            case JsProxy proxy: return proxy.Handle.Value;
            case JsHandle h: return h.Value;
            case IUnionValue u: return ToJs(u.Value, forCall);
            case JsRecord bound when !bound.Source.IsEmpty: return bound.Source.Value;
            case IJsRecord record:
            {
                JsObject o = Js.NewObject();
                foreach (KeyValuePair<string, object?> kv in record.Properties)
                {
                    Js.Set(o, kv.Key, ToJs(kv.Value, false));
                }
                return JsValue.FromObject(o);
            }
            case IReadOnlyDictionary<string, JsValue> bag:
            {
                // A TypeScript Record<string, unknown> argument made in C#: its entries become the object's own properties.
                JsObject o = Js.NewObject();
                foreach (KeyValuePair<string, JsValue> kv in bag)
                {
                    Js.Set(o, kv.Key, kv.Value);
                }
                return JsValue.FromObject(o);
            }
            case ProxyCallback callback:
                return JsValue.FromObject(Js.NewFunction("callback", callback.Length, (_, args) => ToJs(callback.Invoke(this, args.ToArray()), false)));
            case Delegate d when DelegateCallbacks.TryWrap(d) is { } wrapped:
                return ToJs(wrapped, forCall);
            case Delegate d:
                throw new NotSupportedException("A C# delegate (" + d.GetType().Name + ") cannot be passed to script by a proxy unless the generated member wraps it (ProxyCallback); subscribe with the generated event instead.");
            case System.Collections.IDictionary map:
            {
                // A Dictionary<string, T> becomes a plain object, each value converted as an argument is.
                var o = Js.NewObject();
                foreach (System.Collections.DictionaryEntry entry in map)
                {
                    Js.Set(o, (string)entry.Key, ToJs(entry.Value, false));
                }
                return JsValue.FromObject(o);
            }
            case IEnumerable sequence:
            {
                var items = new List<JsValue>();
                foreach (object? item in sequence)
                {
                    items.Add(ToJs(item, false));
                }
                return JsValue.FromObject(Js.NewArray(items));
            }
            default:
                throw new NotSupportedException("A value of type " + value.GetType().FullName + " cannot be passed to script by a proxy.");
        }
    }

    private JsValue[] Args(object?[] args)
    {
        var list = new List<JsValue>(args.Length);
        foreach (object? a in args)
        {
            if (a is JsRest rest)
            {
                if (rest.Items is IEnumerable e)
                {
                    foreach (object? item in e)
                    {
                        list.Add(ToJs(item, true));
                    }
                }
                continue;
            }
            list.Add(ToJs(a, true));
        }
        // Trailing omitted optional arguments are left off so the callee sees fewer arguments, as it would from script.
        int n = list.Count;
        while (n > 0 && list[n - 1].IsUndefined)
        {
            n--;
        }
        if (n < list.Count)
        {
            list.RemoveRange(n, list.Count - n);
        }
        return [.. list];
    }

    private JsValue CallMember(object target, string name, object?[] args)
    {
        JsObject obj = ObjectOf(target, name);
        JsValue[] argv = Args(args);
        return context.Enter(() =>
        {
            JsValue fn = Js.Get(obj, name);
            if (!JsRealm.IsCallable(fn))
            {
                throw new InvalidOperationException("'" + name + "' is not a function on " + Js.Describe(JsValue.FromObject(obj)) + ".");
            }
            return Js.Call(fn, JsValue.FromObject(obj), argv);
        });
    }

    // ---- properties ----

    /// <inheritdoc />
    public override object? GetProperty(object target, string name)
    {
        JsObject obj = ObjectOf(target, name);
        return context.Enter(() => Js.Get(obj, name));
    }

    /// <inheritdoc />
    public override void SetProperty(object target, string name, object? value)
    {
        JsObject obj = ObjectOf(target, name);
        JsValue v = ToJs(value, false);
        context.Enter(() =>
        {
            if (!Js.Set(obj, name, v))
            {
                throw new InvalidOperationException("The property '" + name + "' of " + Js.Describe(JsValue.FromObject(obj)) + " is read-only.");
            }
            return 0;
        });
    }

    /// <inheritdoc />
    public override object? GetItem(object target, object key)
    {
        JsObject obj = ObjectOf(target, "[]");
        JsValue k = ToJs(key, true);
        return context.Enter(() => Js.Get(obj, k));
    }

    /// <inheritdoc />
    public override void SetItem(object target, object key, object? value)
    {
        JsObject obj = ObjectOf(target, "[]");
        JsValue k = ToJs(key, true);
        JsValue v = ToJs(value, false);
        context.Enter(() =>
        {
            Js.DefineData(obj, k, v);
            return 0;
        });
    }

    // ---- calls ----

    /// <inheritdoc />
    public override object? Invoke(object target, string name, object?[] args) => CallMember(target, name, args);

    /// <inheritdoc />
    public override async Task<object?> InvokeAsync(object target, string name, object?[] args)
    {
        JsValue promise = CallMember(target, name, args);
        return await context.Bridge.ToTask(Realm, promise).ConfigureAwait(true);
    }

    /// <inheritdoc />
    public override object? CallFunction(object target, object?[] args)
    {
        JsValue fn = ValueOf(target);
        JsValue[] argv = Args(args);
        return context.Enter(() => Js.Call(fn, JsValue.Undefined, argv));
    }

    /// <inheritdoc />
    public override async Task<object?> CallFunctionAsync(object target, object?[] args)
    {
        JsValue promise = (JsValue)CallFunction(target, args)!;
        return await context.Bridge.ToTask(Realm, promise).ConfigureAwait(true);
    }

    /// <inheritdoc />
    public override JsValue ToValue(object? value) => ToJs(value, false);

    // ---- module-level members ----

    private readonly Dictionary<string, JsObject> _namespaces = new(StringComparer.Ordinal);

    /// <summary>
    /// The namespace object of a module. The specifier resolves through the page's import map as an import from the document would (HTML
    /// "resolve a module specifier"). A module the page has not loaded yet is fetched and evaluated first: called from C# code on the
    /// event-loop thread outside any task, this runs the loop's tasks until the module has evaluated (the way a synchronous API waits);
    /// from inside script or a task it cannot, and throws instead.
    /// </summary>
    private JsObject ModuleNamespace(string specifier)
    {
        Uri url = context.Modules.ResolveModuleSpecifier(specifier, context.Modules.DocumentUrl);
        if (_namespaces.TryGetValue(url.AbsoluteUri, out JsObject? known))
        {
            return known;
        }
        JsValue promise = context.StartModule(url.AbsoluteUri);
        JsPromise? p = Js.AsPromise(promise);
        if (p is { State: JsPromiseState.Pending } && !context.InScriptEntry && !context.Loop.IsRunningTask)
        {
            // Bounded: a module graph that never settles must not hang the caller.
            for (int tasks = 0; p.State == JsPromiseState.Pending && tasks < 100_000 && !context.Terminated.IsCancellationRequested; tasks++)
            {
                if (!context.Loop.AwaitParse(context.Terminated, modulesOnly: true) && !context.Loop.RunNextTask())
                {
                    break;
                }
            }
        }
        if (p is { State: JsPromiseState.Fulfilled } && p.Result.AsObject is { } ns)
        {
            _namespaces[url.AbsoluteUri] = ns;
            return ns;
        }
        if (p is { State: JsPromiseState.Rejected })
        {
            throw new InvalidOperationException("The module '" + specifier + "' failed to load: " + Js.ToDisplayString(p.Result));
        }
        throw new InvalidOperationException("The module '" + specifier + "' is not loaded yet, and this call is inside script or a task, which cannot wait for it; import it first (the page's module graph, or WebPage.ImportModuleAsync).");
    }

    /// <summary>Walks a dotted export path from a module namespace; returns the value and the object it was read from (the call's <c>this</c>).</summary>
    private (JsValue Value, JsValue Owner) Resolve(JsObject ns, string specifier, string path)
    {
        JsValue owner = JsValue.Undefined;
        JsValue cur = JsValue.FromObject(ns);
        foreach (string part in path.Split('.'))
        {
            if (cur.AsObject is not { } o)
            {
                throw new InvalidOperationException("'" + path + "' is not reachable in module '" + specifier + "': '" + part + "' is read from " + Js.Describe(cur) + ".");
            }
            owner = cur;
            cur = Js.Get(o, part);
        }
        return (cur, owner);
    }

    private JsValue CallExport(string specifier, string path, object?[] args)
    {
        JsValue[] argv = Args(args);
        JsObject ns = ModuleNamespace(specifier);
        return context.Enter(() =>
        {
            (JsValue fn, JsValue owner) = Resolve(ns, specifier, path);
            if (!JsRealm.IsCallable(fn))
            {
                throw new InvalidOperationException("'" + path + "' of module '" + specifier + "' is not a function (" + Js.Describe(fn) + ").");
            }
            return Js.Call(fn, path.Contains('.', StringComparison.Ordinal) ? owner : JsValue.Undefined, argv);
        });
    }

    private JsValue CallStatic(string specifier, string exportName, string name, object?[] args) => CallExport(specifier, exportName + "." + name, args);

    /// <inheritdoc />
    public override JsHandle Construct(string moduleSpecifier, string exportName, object?[] args)
    {
        JsValue[] argv = Args(args);
        JsObject ns = ModuleNamespace(moduleSpecifier);
        JsValue made = context.Enter(() =>
        {
            (JsValue ctor, _) = Resolve(ns, moduleSpecifier, exportName);
            if (!JsRealm.IsCallable(ctor))
            {
                throw new InvalidOperationException("'" + exportName + "' of module '" + moduleSpecifier + "' is not a constructor (" + Js.Describe(ctor) + ").");
            }
            return Js.Construct(ctor, argv);
        });
        return new JsHandle(Realm, made);
    }

    /// <inheritdoc />
    public override object? GetStatic(string moduleSpecifier, string exportName, string name) => GetExport(moduleSpecifier, exportName + "." + name);

    /// <inheritdoc />
    public override void SetStatic(string moduleSpecifier, string exportName, string name, object? value) => SetExport(moduleSpecifier, exportName + "." + name, value);

    /// <inheritdoc />
    public override object? GetExport(string moduleSpecifier, string path)
    {
        JsObject ns = ModuleNamespace(moduleSpecifier);
        return context.Enter(() => Resolve(ns, moduleSpecifier, path).Value);
    }

    /// <inheritdoc />
    public override void SetExport(string moduleSpecifier, string path, object? value)
    {
        JsValue v = ToJs(value, false);
        JsObject ns = ModuleNamespace(moduleSpecifier);
        context.Enter(() =>
        {
            int dot = path.LastIndexOf('.');
            if (dot < 0)
            {
                throw new InvalidOperationException("'" + path + "' is a module export; a module's exports cannot be assigned.");
            }
            (JsValue owner, _) = Resolve(ns, moduleSpecifier, path[..dot]);
            if (owner.AsObject is not { } o || !Js.Set(o, path[(dot + 1)..], v))
            {
                throw new InvalidOperationException("'" + path + "' of module '" + moduleSpecifier + "' cannot be set.");
            }
            return 0;
        });
    }

    /// <inheritdoc />
    public override object? InvokeStatic(string moduleSpecifier, string exportName, string name, object?[] args) => CallStatic(moduleSpecifier, exportName, name, args);

    /// <inheritdoc />
    public override async Task<object?> InvokeStaticAsync(string moduleSpecifier, string exportName, string name, object?[] args) =>
        await context.Bridge.ToTask(Realm, CallStatic(moduleSpecifier, exportName, name, args)).ConfigureAwait(true);

    /// <inheritdoc />
    public override object? InvokeExport(string moduleSpecifier, string path, object?[] args) => CallExport(moduleSpecifier, path, args);

    /// <inheritdoc />
    public override async Task<object?> InvokeExportAsync(string moduleSpecifier, string path, object?[] args) =>
        await context.Bridge.ToTask(Realm, CallExport(moduleSpecifier, path, args)).ConfigureAwait(true);

    // ---- events ----

    /// <inheritdoc />
    public override void AddListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler)
    {
        if (target is not EventTarget et)
        {
            throw new NotSupportedException("Events can be subscribed on platform event targets (elements, the document, the window); got " + target.GetType().FullName + ".");
        }
        var listener = new Adapter<TArgs>(this, target, handler);
        _listeners.Add((target, eventName, handler, listener));
        et.AddEventListener(eventName, listener);
    }

    /// <inheritdoc />
    public override void RemoveListener<TArgs>(object target, string eventName, EventHandler<TArgs> handler)
    {
        for (int i = 0; i < _listeners.Count; i++)
        {
            (object t, string n, Delegate h, EventListener l) = _listeners[i];
            if (ReferenceEquals(t, target) && n == eventName && h.Equals(handler))
            {
                _listeners.RemoveAt(i);
                ((EventTarget)target).RemoveEventListener(eventName, l);
                return;
            }
        }
    }

    private sealed class Adapter<TArgs>(ScriptProxyHost host, object target, EventHandler<TArgs> handler) : EventListener
    {
        public void HandleEvent(Event @event)
        {
            TArgs args;
            if (@event is TArgs direct)
            {
                args = direct;
            }
            else if (EventArgsFactory<TArgs>.Create is { } make)
            {
                args = make(new JsHandle(host.Realm, host.Realm.Wrap(@event)));
            }
            else
            {
                throw new InvalidCastException("An event cannot be given to a handler of " + typeof(TArgs).FullName + ".");
            }
            handler(target, args);
        }
    }

    // ---- results ----

    /// <inheritdoc />
    public override T Convert<T>(object? raw)
    {
        JsValue v = raw switch
        {
            JsValue j => j,
            null => JsValue.Undefined,
            _ => ToJs(raw, false),
        };
        Type t = typeof(T);
        if (t == typeof(JsValue))
        {
            return (T)(object)v;
        }
        if (t == typeof(object))
        {
            return (T)ToObject(v)!;
        }
        if (t == typeof(string))
        {
            return v.IsNullish ? default! : (T)(object)StringOf(v);
        }
        if (t == typeof(double))
        {
            return (T)(object)NumberOf(v, t);
        }
        if (t == typeof(double?))
        {
            return v.IsNullish ? default! : (T)(object)NumberOf(v, t);
        }
        if (t == typeof(int))
        {
            return (T)(object)(int)NumberOf(v, t);
        }
        if (t == typeof(int?))
        {
            return v.IsNullish ? default! : (T)(object)(int)NumberOf(v, t);
        }
        if (t == typeof(long))
        {
            return (T)(object)(long)NumberOf(v, t);
        }
        if (t == typeof(bool))
        {
            return (T)(object)BoolOf(v, t);
        }
        if (t == typeof(bool?))
        {
            return v.IsNullish ? default! : (T)(object)BoolOf(v, t);
        }
        if (t == typeof(BigInteger))
        {
            return v.IsBigInt ? (T)(object)v.AsBigInt : throw Cannot(v, t);
        }
        if (t == typeof(DateTimeOffset) || t == typeof(DateTimeOffset?) || t == typeof(DateTime) || t == typeof(DateTime?))
        {
            return (T)DateOf(v, t)!;
        }
        // A delegate or a value tuple the generated code registered (JsConversions) before asking for this result type.
        if (DelegateMaker<T>.Create is { } makeDelegate)
        {
            return v.IsNullish ? default! : JsRealm.IsCallable(v) ? makeDelegate(new JsHandle(Realm, v)) : throw Cannot(v, t);
        }
        if (TupleMaker<T>.Create is { } makeTuple)
        {
            return v.IsNullish ? default! : makeTuple(this, ListOf<JsValue>(v, t));
        }
        if (ListMaker<T>.Create is { } makeList)
        {
            return v.IsNullish ? default! : makeList(this, ListOf<JsValue>(v, t));
        }
        if (DictionaryMaker<T>.Create is { } makeDictionary)
        {
            return v.IsNullish ? default! : makeDictionary(this, EntriesOf(v, t));
        }
        if (typeof(JsProxy).IsAssignableFrom(t))
        {
            if (v.IsNullish)
            {
                return default!;
            }
            return ProxyMaker<T>.Create is { } makeProxy && v.IsObject ? makeProxy(new JsHandle(Realm, v)) : throw Cannot(v, t);
        }
        if (RecordMaker<T>.Create is { } makeRecord)
        {
            if (v.IsNullish)
            {
                return default!;
            }
            if (!v.IsObject)
            {
                throw Cannot(v, t);
            }
            T record = makeRecord();
            ((JsRecord)(object)record!).Bind(new JsHandle(Realm, v));
            return record;
        }
        if (typeof(PlatformObject).IsAssignableFrom(t))
        {
            return v.IsNullish ? default! : v.AsObject is JsHostObject { Target: T target } ? target : throw Cannot(v, t);
        }
        if (t == typeof(Task))
        {
            return (T)(object)AwaitVoid(v);
        }
        if (t == typeof(Task<bool>))
        {
            return (T)(object)Await<bool>(v);
        }
        if (t == typeof(Task<double>))
        {
            return (T)(object)Await<double>(v);
        }
        if (t == typeof(Task<string>))
        {
            return (T)(object)Await<string>(v);
        }
        if (t == typeof(Task<JsValue>))
        {
            return (T)(object)Await<JsValue>(v);
        }
        if (t == typeof(Task<object>))
        {
            return (T)(object)Await<object>(v);
        }
        if (t == typeof(IReadOnlyList<string>))
        {
            return (T)(object)ListOf<string>(v, t);
        }
        if (t == typeof(IReadOnlyList<double>))
        {
            return (T)(object)ListOf<double>(v, t);
        }
        if (t == typeof(IReadOnlyList<bool>))
        {
            return (T)(object)ListOf<bool>(v, t);
        }
        if (t == typeof(IReadOnlyList<JsValue>))
        {
            return (T)(object)ListOf<JsValue>(v, t);
        }
        if (t == typeof(IReadOnlyList<Element>))
        {
            return (T)(object)ListOf<Element>(v, t);
        }
        if (t == typeof(IReadOnlyList<HTMLElement>))
        {
            return (T)(object)ListOf<HTMLElement>(v, t);
        }
        if (t == typeof(IReadOnlyList<Node>))
        {
            return (T)(object)ListOf<Node>(v, t);
        }
        if (v.IsNullish && !t.IsValueType)
        {
            return default!;
        }
        // A union type: the first member type that accepts the value holds it (the default value of the struct says how to build one).
        if (t.IsValueType && default(T) is IUnionValue union && !v.IsNullish && union.FromScript(new UnionMemberConverter(this), v) is { } made)
        {
            return (T)made;
        }
        throw new NotSupportedException("A proxy cannot convert a script value (" + Js.Describe(v) + ") to " + t.FullName + "; use JsValue, a primitive, a platform object type, a list of those or a Task of those.");
    }

    private static object? ToObject(JsValue v)
    {
        if (v.IsNullish)
        {
            return null;
        }
        if (v.IsString)
        {
            return v.AsString;
        }
        if (v.IsNumber)
        {
            return v.AsNumber;
        }
        if (v.IsBoolean)
        {
            return v.AsBoolean;
        }
        if (v.IsBigInt)
        {
            return v.AsBigInt;
        }
        if (v.AsObject is JsHostObject { Target: PlatformObject p })
        {
            return p;
        }
        return v;
    }

    private string StringOf(JsValue v) => v.IsString ? v.AsString : throw Cannot(v, typeof(string));

    private double NumberOf(JsValue v, Type t) => v.IsNumber ? v.AsNumber : throw Cannot(v, t);

    private bool BoolOf(JsValue v, Type t) => v.IsBoolean ? v.AsBoolean : throw Cannot(v, t);

    // A Date is its time value (ECMA-262 21.4): the instant in UTC. An invalid Date (NaN) has no DateTimeOffset or DateTime, so reading one as a
    // non-nullable type throws, and reading it as a nullable type gives null.
    private object? DateOf(JsValue v, Type t)
    {
        bool nullable = Nullable.GetUnderlyingType(t) != null;
        if (v.IsNullish && nullable)
        {
            return null;
        }

        if (!v.IsObject || ScriptValues.KindOf(Realm, v) != ScriptValues.KeyKind.Date)
        {
            throw Cannot(v, t);
        }

        double ms = ScriptValues.DateValue(Realm, v);
        if (double.IsNaN(ms))
        {
            return nullable ? null : throw new InvalidOperationException("The script value is an Invalid Date, which has no " + t.Name + "; read it as a nullable type or a JsValue.");
        }

        // The .NET range is years 1 to 9999; a Date reaches further (+-8.64e15 ms), so a value outside it is a typed error, not a wrapped one.
        if (ms < -62135596800000d || ms > 253402300799999d)
        {
            throw new InvalidCastException("The Date " + ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ms is outside the years 1 to 9999 that " + t.Name + " holds.");
        }

        DateTimeOffset moment = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
        return (Nullable.GetUnderlyingType(t) ?? t) == typeof(DateTime) ? moment.UtcDateTime : moment;
    }

    private InvalidCastException Cannot(JsValue v, Type t) => new("The script value " + Js.Describe(v) + " is not a " + t.Name + ".");

    // The own enumerable string-keyed properties of a script object, in order.
    private List<KeyValuePair<string, JsValue>> EntriesOf(JsValue v, Type t)
    {
        if (v.AsObject is not { } obj || Js.IsArray(v))
        {
            throw Cannot(v, t);
        }
        var entries = new List<KeyValuePair<string, JsValue>>();
        foreach (JsValue key in Js.OwnKeys(obj, onlyEnumerable: true))
        {
            if (key.IsString)
            {
                entries.Add(new KeyValuePair<string, JsValue>(key.AsString, Js.Get(obj, key.AsString)));
            }
        }
        return entries;
    }

    private List<TItem> ListOf<TItem>(JsValue v, Type t)
    {
        if (v.IsNullish)
        {
            return default!;
        }
        if (v.AsObject is not { } array || !Js.IsArray(v))
        {
            throw Cannot(v, t);
        }
        int length = checked((int)Js.ToNumber(Js.Get(array, "length")));
        var list = new List<TItem>(Math.Min(length, 4096));
        for (int i = 0; i < length; i++)
        {
            list.Add(Convert<TItem>(Js.Get(array, JsValue.FromString(i.ToString(CultureInfo.InvariantCulture)))));
        }
        return list;
    }

    private async Task AwaitVoid(JsValue v) => _ = await context.Bridge.ToTask(Realm, v).ConfigureAwait(true);

    private async Task<TResult> Await<TResult>(JsValue v) => Convert<TResult>(await context.Bridge.ToTask(Realm, v).ConfigureAwait(true));
}

/// <summary>Makes the argument object of a C# event handler from the script wrapper of the event, for argument types that are proxies rather than platform events.</summary>
internal static class EventArgsFactory<TArgs>
{
    /// <summary>Set by <see cref="Proxies.JsEventArgs.Register{TArgs}"/>.</summary>
    public static Func<JsHandle, TArgs>? Create;
}

/// <summary>Lets a union type try its member types in order on a script value (see <see cref="IUnionValue.FromScript"/>).</summary>
internal sealed class UnionMemberConverter(ScriptProxyHost host) : IUnionConverter
{
    public bool TryConvert<T>(object? raw, out T value)
    {
        try
        {
            value = host.Convert<T>(raw);
            return true;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidCastException or ArgumentException or InvalidOperationException or FormatException)
        {
            value = default!;
            return false;
        }
    }
}
