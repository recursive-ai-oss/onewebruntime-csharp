using System;
using System.Collections.Generic;
using RecursiveAI.OneEcma;
using RecursiveAI.OneWebRuntime.Bindings;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Crypto;

// Script passes the AlgorithmIdentifier and JsonWebKey dictionaries as plain objects: they are read here, before the operation runs
// (Web Cryptography API 18.4.4, "normalize an algorithm"; 14.3.9 step 2).
public partial class SubtleCrypto
{
    private static readonly string[] AlgorithmMembers =
    [
        "additionalData", "counter", "hash", "info", "iterations", "iv", "label", "length", "modulusLength", "name", "namedCurve", "public",
        "publicExponent", "salt", "saltLength", "tagLength",
    ];

    private NormalizedAlgorithm Normalize(Union<object, string> identifier, string operation)
    {
        if (!identifier.Is2 && identifier.As1() is JsValue { AsObject: { } o } v && _context is { } context)
        {
            identifier = new Union<object, string>((object)Members(new Arg(context.Realm, "SubtleCrypto", "algorithm", "algorithm"), o, nested: true));
        }

        return Algorithms.Normalize(identifier, operation);
    }

    private static Dictionary<string, object?> Members(in Arg a, JsObject o, bool nested)
    {
        var members = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (string name in AlgorithmMembers)
        {
            JsValue value = a.Js.Get(o, name);
            if (!value.IsUndefined)
            {
                members[name] = Member(a, name, value, nested);
            }
        }

        return members;
    }

    private static object Member(in Arg a, string name, JsValue value, bool nested)
    {
        switch (name)
        {
            case "name" or "namedCurve":
                return Conv.DomString(a, value);
            case "iterations" or "length" or "modulusLength" or "saltLength" or "tagLength":
                // [EnforceRange]: a value outside the integer range is an error, not wrapped.
                double number = a.Js.ToNumber(value);
                return number is >= 0 and <= uint.MaxValue
                    ? (uint)number
                    : throw WebErrors.TypeError("The '" + name + "' member is out of range.");
            case "hash":
                // A HashAlgorithmIdentifier: a name, or a dictionary with one.
                return value.AsObject is { } hash && nested ? Members(a, hash, nested: false) : Conv.DomString(a, value);
            case "public":
                return value.AsObject is JsHostObject { Target: CryptoKey key } ? key : value;
            default:
                // The rest are buffer sources; anything else is left for the operation to reject.
                return Buffers.TryBytes(a.Realm, value, out byte[] bytes) ? bytes : value;
        }
    }

    private object KeyData(KeyFormat format, object keyData)
    {
        if (format == KeyFormat.Jwk && keyData is JsValue { IsObject: true } value && _context is { } context)
        {
            var argument = new Arg(context.Realm, "SubtleCrypto.ImportKey", "importKey(format, keyData, algorithm, extractable, keyUsages)", "keyData");
            return JsonWebKeyJs.FromJs(argument, value);
        }

        return keyData;
    }
}
