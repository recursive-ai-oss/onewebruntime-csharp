using System;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Bindings;

/// <summary>The kinds of IDL type that distinguish overloads and union members (Web IDL 3.2.25 and 3.7.7).</summary>
internal enum TypeKind
{
    Any,
    Object,
    Buffer,
    Interface,
    CallbackFunction,
    CallbackInterface,
    Dictionary,
    Record,
    Sequence,
    Boolean,
    Numeric,
    BigInt,
    String,
}

/// <summary>One candidate type at the distinguishing argument.</summary>
/// <param name="Kind">The kind of type.</param>
/// <param name="Brand">The interface's brand for <see cref="TypeKind.Interface"/>.</param>
/// <param name="Nullable">Whether the type admits null.</param>
internal readonly record struct TypeTest(TypeKind Kind, JsBrand? Brand = null, bool Nullable = false);

/// <summary>Overload resolution and union member selection by the runtime type of a script value.</summary>
internal static class Overload
{
    /// <summary>
    /// Returns the index of the candidate that <paramref name="v"/> selects, or -1. Follows Web IDL 3.7.7 step "if V is ... then": null and undefined first,
    /// then platform objects, callables, iterables, other objects, then the primitive kinds.
    /// </summary>
    public static int Pick(WebRealm realm, JsValue v, params ReadOnlySpan<TypeTest> candidates)
    {
        if (v.IsNullish)
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                if (candidates[i].Nullable || candidates[i].Kind is TypeKind.Dictionary or TypeKind.Any)
                {
                    return i;
                }
            }
        }
        if (v.AsObject is { } obj)
        {
            if (obj is JsHostObject { Brand: { } brand })
            {
                for (int i = 0; i < candidates.Length; i++)
                {
                    if (candidates[i].Kind == TypeKind.Interface && brand.Implements(candidates[i].Brand!))
                    {
                        return i;
                    }
                }
            }
            if (First(candidates, TypeKind.Buffer) is var bf and >= 0 && Buffers.IsBufferSource(realm, v))
            {
                return bf;
            }
            if (JsRealm.IsCallable(v) && First(candidates, TypeKind.CallbackFunction) is var f and >= 0)
            {
                return f;
            }
            if (First(candidates, TypeKind.Sequence) is var s and >= 0 && realm.Js.Get(obj, realm.Js.WellKnownSymbol("iterator")) is var m && JsRealm.IsCallable(m))
            {
                return s;
            }
            foreach (var kind in (ReadOnlySpan<TypeKind>)[TypeKind.CallbackInterface, TypeKind.Dictionary, TypeKind.Record, TypeKind.Object, TypeKind.Any])
            {
                int k = First(candidates, kind);
                if (k >= 0)
                {
                    return k;
                }
            }
            // Web IDL §3.2.25 "union" steps 11-16: any other object converts like a primitive does, to the string type first, so
            // a union with DOMString accepts an object through ToString.
            return PickPrimitive(candidates);
        }
        if (v.IsBoolean && First(candidates, TypeKind.Boolean) is var b and >= 0)
        {
            return b;
        }
        if (v.IsNumber && First(candidates, TypeKind.Numeric) is var n and >= 0)
        {
            return n;
        }
        if (v.IsBigInt && First(candidates, TypeKind.BigInt) is var g and >= 0)
        {
            return g;
        }
        return PickPrimitive(candidates);
    }

    // Anything else converts to the string type if there is one, else to a number, a boolean or a bigint, else any.
    private static int PickPrimitive(ReadOnlySpan<TypeTest> candidates)
    {
        foreach (var kind in (ReadOnlySpan<TypeKind>)[TypeKind.String, TypeKind.Numeric, TypeKind.Boolean, TypeKind.BigInt, TypeKind.Any])
        {
            int k = First(candidates, kind);
            if (k >= 0)
            {
                return k;
            }
        }
        return -1;
    }

    private static int First(ReadOnlySpan<TypeTest> candidates, TypeKind kind)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            if (candidates[i].Kind == kind)
            {
                return i;
            }
        }
        return -1;
    }
}
