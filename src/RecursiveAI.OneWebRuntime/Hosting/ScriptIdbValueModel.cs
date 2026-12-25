using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Files;
using RecursiveAI.OneWebRuntime.Html;
using EngineValue = RecursiveAI.OneEcma.SerializedValue;
using RecursiveAI.OneWebRuntime.IndexedDb.Engine;

namespace RecursiveAI.OneWebRuntime.Hosting;

/// <summary>
/// How IndexedDB reads script values in a document that has script (IndexedDB §7 "ECMAScript binding"): values are stored as the script engine's
/// structured-clone bytes (<c>StructuredSerializeForStorage</c>), keys are converted from script values, and key paths read own properties.
/// Plain C# values (what a C# caller stores) keep the compact plain encoding unless they hold something only the engine can write: a platform
/// object such as a <c>File</c>, or script <c>undefined</c>. Either kind of record reads back by its own magic.
/// </summary>
/// <remarks>Threading: the environment's event-loop thread.</remarks>
internal sealed class ScriptIdbValueModel(ScriptingContext context) : IIdbValueModel
{
    private const int MaxPlainDepth = 64;

    private static readonly byte[] s_magic = [(byte)'O', (byte)'E', (byte)'S', (byte)'C'];

    private WebRealm Realm => context.Realm;

    private ScriptCloneHost Host => (ScriptCloneHost)context.ForeignCloneHost!;

    private static PlainValueModel Plain => PlainValueModel.Instance;

    /// <inheritdoc />
    public byte[] Serialize(object? value)
    {
        if (!NeedsEngine(value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0))
        {
            return Plain.Serialize(value);
        }

        try
        {
            EngineValue record = context.Engine.Serialize(ToScript(value), new StructuredCloneOptions { Host = Host, AllowSharedMemory = false });
            return record.IsPersistable ? record.ToArray() : throw new DomError("DataCloneError", "The value holds a live object that cannot be stored.");
        }
        catch (JsException e)
        {
            throw new DomError("DataCloneError", MessageOf(e));
        }
    }

    /// <inheritdoc />
    public object? Deserialize(byte[] data)
    {
        if (data.Length < s_magic.Length || !data.AsSpan(0, s_magic.Length).SequenceEqual(s_magic))
        {
            return Plain.Deserialize(data);
        }

        try
        {
            JsValue value = Realm.Js.Deserialize(EngineValue.FromBytes(data), new StructuredCloneOptions { Host = Host });
            return FromScript(value);
        }
        catch (JsException e)
        {
            throw new DomError("DataCloneError", MessageOf(e));
        }
        catch (Exception e) when (e is not DomError)
        {
            throw new DomError("UnknownError", "The stored value is damaged.");
        }
    }

    // A script value as C# sees it: primitives as themselves, a platform object as itself, anything else stays a script value.
    private static object? FromScript(JsValue v)
    {
        if (v.IsUndefined)
        {
            return UndefinedValue.Instance;
        }

        return Conv.Any(default, v);
    }

    private string MessageOf(JsException e) =>
        e.Value.AsObject is { } error && Realm.Js.Get(error, "message") is { IsString: true } message ? message.AsString : "The value could not be cloned.";

    private JsValue ToScript(object? value) => value is JsValue v ? v : Out.Any(Realm, value);

    // Whether a value holds anything the plain encoding cannot write; deeper than the plain limit is left to the plain encoder's own error.
    private static bool NeedsEngine(object? value, HashSet<object> seen, int depth)
    {
        switch (value)
        {
            case null:
                return false;
            case JsValue or UndefinedValue or PlatformObject:
                return true;
            case string or bool or byte[] or DateTime or DateTimeOffset:
                return false;
        }

        if (depth > MaxPlainDepth || !seen.Add(value))
        {
            return false;
        }

        switch (value)
        {
            case Dictionary<string, object?> dict:
                foreach (KeyValuePair<string, object?> kv in dict)
                {
                    if (NeedsEngine(kv.Value, seen, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            case IReadOnlyList<object?> list:
                foreach (object? item in list)
                {
                    if (NeedsEngine(item, seen, depth + 1))
                    {
                        return true;
                    }
                }

                return false;
            default:
                return false;
        }
    }

    // ---- keys (IndexedDB §7.4) ----

    /// <inheritdoc />
    public KeyConversion ToKey(object? value) => ToKeyCore(value, new HashSet<object>(ReferenceEqualityComparer.Instance), 0);

    private KeyConversion ToKeyCore(object? v, HashSet<object> seen, int depth)
    {
        if (depth > MaxPlainDepth)
        {
            return KeyConversion.Invalid;
        }

        switch (v)
        {
            case UndefinedValue:
                return KeyConversion.Invalid;
            case JsValue script:
                return ScriptKey(script, seen, depth);
            case IReadOnlyList<object?> list:
                {
                    if (!seen.Add(list))
                    {
                        return KeyConversion.Invalid;
                    }

                    var items = new Key[list.Count];
                    for (int i = 0; i < items.Length; i++)
                    {
                        KeyConversion c = ToKeyCore(list[i], seen, depth + 1);
                        if (c.IsInvalid)
                        {
                            return KeyConversion.Invalid;
                        }

                        items[i] = c.Key!;
                    }

                    return KeyConversion.Of(Key.FromArray(items));
                }

            default:
                return Plain.ToKey(v);
        }
    }

    private KeyConversion ScriptKey(JsValue v, HashSet<object> seen, int depth)
    {
        switch (ScriptValues.KindOf(Realm, v))
        {
            case ScriptValues.KeyKind.Number:
                return double.IsNaN(v.AsNumber) ? KeyConversion.Invalid : KeyConversion.Of(Key.FromNumber(v.AsNumber));
            case ScriptValues.KeyKind.String:
                return KeyConversion.Of(Key.FromString(v.AsString));
            case ScriptValues.KeyKind.Date:
                {
                    double ms = ScriptValues.DateValue(Realm, v);
                    return double.IsNaN(ms) ? KeyConversion.Invalid : KeyConversion.Of(Key.FromDate(ms));
                }

            case ScriptValues.KeyKind.Binary:
                return Buffers.TryBytes(Realm, v, out byte[] bytes) ? KeyConversion.Of(Key.FromBinary(bytes)) : KeyConversion.Invalid;
            case ScriptValues.KeyKind.Array:
                {
                    JsObject array = v.AsObject!;
                    if (!seen.Add(array))
                    {
                        return KeyConversion.Invalid;
                    }

                    double length = Realm.Js.ToNumber(Realm.Js.Get(array, "length"));
                    if (length > 1 << 24)
                    {
                        return KeyConversion.Invalid;
                    }

                    var items = new Key[(int)length];
                    for (int i = 0; i < items.Length; i++)
                    {
                        string index = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        // IndexedDB §7.4 step: a hole (no own property) is "invalid".
                        if (!ScriptValues.HasOwn(Realm, v, index))
                        {
                            return KeyConversion.Invalid;
                        }

                        KeyConversion c = ScriptKey(Realm.Js.Get(array, index), seen, depth + 1);
                        if (c.IsInvalid)
                        {
                            return KeyConversion.Invalid;
                        }

                        items[i] = c.Key!;
                    }

                    return KeyConversion.Of(Key.FromArray(items));
                }

            default:
                return KeyConversion.Invalid;
        }
    }

    /// <inheritdoc />
    public KeyConversion ToMultiEntryKey(object? value)
    {
        List<object?>? members = null;
        if (value is JsValue { IsObject: true } script && ScriptValues.KindOf(Realm, script) == ScriptValues.KeyKind.Array)
        {
            JsObject array = script.AsObject!;
            double length = Realm.Js.ToNumber(Realm.Js.Get(array, "length"));
            if (length > 1 << 24)
            {
                return KeyConversion.Invalid;
            }

            members = new List<object?>((int)length);
            for (int i = 0; i < (int)length; i++)
            {
                members.Add(Realm.Js.Get(array, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        else if (value is IReadOnlyList<object?> list)
        {
            members = [.. list];
        }

        if (members is null)
        {
            return ToKey(value);
        }

        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var keys = new List<Key>();
        foreach (object? item in members)
        {
            KeyConversion c = ToKeyCore(item, seen, 1);
            if (!c.IsInvalid && !keys.Contains(c.Key!))
            {
                keys.Add(c.Key!);
            }
        }

        return KeyConversion.Of(Key.FromArray([.. keys]));
    }

    /// <inheritdoc />
    public object? FromKey(Key key) => Plain.FromKey(key);

    // ---- key paths (IndexedDB §7.1, §7.2) ----

    /// <inheritdoc />
    public bool TryEvaluate(object? value, string keyPath, out object? result)
    {
        result = value;
        if (keyPath.Length == 0)
        {
            return true;
        }

        foreach (string id in keyPath.Split('.'))
        {
            if (!Step(result, id, out object? next))
            {
                result = null;
                return false;
            }

            result = next;
        }

        return true;
    }

    private bool Step(object? current, string id, out object? next)
    {
        next = null;
        switch (current)
        {
            case File file when id is "name" or "lastModified" or "size" or "type":
                next = id switch
                {
                    "name" => file.Name,
                    "lastModified" => (double)file.LastModified,
                    "size" => (double)file.Size,
                    _ => file.Type,
                };
                return true;
            case Blob blob when id is "size" or "type":
                next = id == "size" ? (double)blob.Size : blob.Type;
                return true;
            case JsValue { IsObject: true } script:
                {
                    JsObject obj = script.AsObject!;
                    if (obj is JsHostObject { Target: PlatformObject target })
                    {
                        return Step(target, id, out next);
                    }

                    bool isArray = Realm.Js.IsArray(script);
                    if (!(isArray && id == "length") && !ScriptValues.HasOwn(Realm, script, id))
                    {
                        return false;
                    }

                    JsValue got = Realm.Js.Get(obj, id);
                    if (got.IsUndefined)
                    {
                        return false;
                    }

                    next = FromScript(got);
                    return true;
                }

            default:
                return Plain.TryEvaluate(current, id, out next);
        }
    }

    /// <inheritdoc />
    public bool CanInject(object? value, string keyPath)
    {
        string[] ids = keyPath.Split('.');
        for (int i = 0; i < ids.Length - 1; i++)
        {
            // IndexedDB §7.2 steps 2-3: a step through something that is not an object fails; a missing property ends the walk successfully.
            if (!IsObject(value))
            {
                return false;
            }

            if (!Step(value, ids[i], out object? next))
            {
                return true;
            }

            value = next;
        }

        return IsObject(value);
    }

    private static bool IsObject(object? value) =>
        value is JsValue { IsObject: true } script ? script.AsObject is not JsHostObject : value is Dictionary<string, object?> or IReadOnlyList<object?>;

    /// <inheritdoc />
    public void Inject(object? value, string keyPath, Key key)
    {
        if (value is not JsValue { IsObject: true } script)
        {
            Plain.Inject(value, keyPath, key);
            return;
        }

        string[] ids = keyPath.Split('.');
        JsObject current = script.AsObject!;
        for (int i = 0; i < ids.Length - 1; i++)
        {
            if (ScriptValues.HasOwn(Realm, JsValue.FromObject(current), ids[i]) && Realm.Js.Get(current, ids[i]).AsObject is { } existing)
            {
                current = existing;
                continue;
            }

            JsObject created = Realm.Js.NewObject();
            Realm.Js.DefineData(current, ids[i], JsValue.FromObject(created));
            current = created;
        }

        Realm.Js.DefineData(current, ids[^1], ToScript(Plain.FromKey(key)));
    }
}
