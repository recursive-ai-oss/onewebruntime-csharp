using System;
using System.Collections.Generic;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>
/// The parameters of an algorithm argument, read the same way whether the caller passed a typed dictionary (<see cref="AesGcmParams"/>…)
/// or a bag of members keyed by their Web IDL names (<c>iv</c>, <c>hash</c>, <c>namedCurve</c>…), which is what bindings produce from a script object.
/// </summary>
internal sealed class ParamBag
{
    internal static readonly ParamBag Empty = new(new Dictionary<string, object?>());

    private readonly Dictionary<string, object?> _values;

    private ParamBag(Dictionary<string, object?> values) => _values = values;

    internal static ParamBag From(object source)
    {
        switch (source)
        {
            case ParamBag bag:
                return bag;
            case IReadOnlyDictionary<string, object?> ro:
                return new ParamBag(new Dictionary<string, object?>(ro, StringComparer.Ordinal));
            case IDictionary<string, object?> rw:
                return new ParamBag(new Dictionary<string, object?>(rw, StringComparer.Ordinal));
            case Algorithm a:
                return new ParamBag(Flatten(a));
            default:
                throw WebErrors.TypeError("The algorithm must be a string or a dictionary with a 'name' member.");
        }
    }

    // Typed dictionaries are read through a type switch; the generator emits plain classes, so no reflection is needed.
    private static Dictionary<string, object?> Flatten(Algorithm a)
    {
        var d = new Dictionary<string, object?>(StringComparer.Ordinal) { ["name"] = a.Name };
        switch (a)
        {
            case AesGcmParams p:
                d["iv"] = p.Iv; d["additionalData"] = p.AdditionalData; d["tagLength"] = p.TagLength;
                break;
            case AeadParams p:
                d["iv"] = p.Iv; d["additionalData"] = p.AdditionalData; d["tagLength"] = p.TagLength;
                break;
            case AesCbcParams p:
                d["iv"] = p.Iv;
                break;
            case AesCtrParams p:
                d["counter"] = p.Counter; d["length"] = (uint)p.Length;
                break;
            case AesKeyGenParams p:
                d["length"] = (uint)p.Length;
                break;
            case AesDerivedKeyParams p:
                d["length"] = (uint)p.Length;
                break;
            case HmacKeyGenParams p:
                d["hash"] = p.Hash; d["length"] = p.Length;
                break;
            case HmacImportParams p:
                d["hash"] = p.Hash; d["length"] = p.Length;
                break;
            case RsaHashedKeyGenParams p:
                d["hash"] = p.Hash; d["modulusLength"] = p.ModulusLength; d["publicExponent"] = p.PublicExponent;
                break;
            case RsaKeyGenParams p:
                d["modulusLength"] = p.ModulusLength; d["publicExponent"] = p.PublicExponent;
                break;
            case RsaHashedImportParams p:
                d["hash"] = p.Hash;
                break;
            case RsaOaepParams p:
                d["label"] = p.Label;
                break;
            case RsaPssParams p:
                d["saltLength"] = p.SaltLength;
                break;
            case EcKeyGenParams p:
                d["namedCurve"] = p.NamedCurve;
                break;
            case EcKeyImportParams p:
                d["namedCurve"] = p.NamedCurve;
                break;
            case EcdsaParams p:
                d["hash"] = p.Hash;
                break;
            case EcdhKeyDeriveParams p:
                d["public"] = p.Public;
                break;
            case Pbkdf2Params p:
                d["salt"] = p.Salt; d["iterations"] = p.Iterations; d["hash"] = p.Hash;
                break;
            case HkdfParams p:
                d["hash"] = p.Hash; d["salt"] = p.Salt; d["info"] = p.Info;
                break;
        }

        return d;
    }

    internal string? Name => _values.TryGetValue("name", out object? n) ? n as string : null;

    internal bool Has(string key) => _values.TryGetValue(key, out object? v) && v is not null;

    private object Required(string key) =>
        _values.TryGetValue(key, out object? v) && v is not null ? v : throw WebErrors.TypeError("Failed to read the '" + key + "' property from the algorithm: Required member is undefined.");

    internal byte[] Bytes(string key) => BufferBytes.Copy(Required(key), "the '" + key + "' member");

    internal byte[]? OptionalBytes(string key) => Has(key) ? Bytes(key) : null;

    internal uint UInt(string key) => Convert.ToUInt32(Required(key), System.Globalization.CultureInfo.InvariantCulture);

    internal uint? OptionalUInt(string key) => Has(key) ? UInt(key) : null;

    internal string Text(string key) => Required(key) as string ?? throw WebErrors.TypeError("The '" + key + "' member must be a string.");

    internal CryptoKey Key(string key) => Required(key) as CryptoKey ?? throw WebErrors.TypeError("The '" + key + "' member must be a CryptoKey.");

    /// <summary>A nested HashAlgorithmIdentifier, normalized for <c>digest</c> (§18.4).</summary>
    internal string Hash(string key = "hash")
    {
        object v = Required(key);
        Union<object, string> id = v switch
        {
            Union<object, string> u => u,
            string s => new Union<object, string>(s),
            _ => new Union<object, string>(v),
        };
        return Algorithms.Normalize(id, "digest").Name;
    }
}

/// <summary>A normalized algorithm (§18.4): the registered name and the caller's parameters.</summary>
internal sealed record NormalizedAlgorithm(string Name, ParamBag Params);

/// <summary>The registered algorithms and what each supports (§18.1 and the algorithm sections), and "normalize an algorithm".</summary>
internal static class Algorithms
{
    private static readonly (string Name, string[] Ops)[] Registry =
    [
        ("RSASSA-PKCS1-v1_5", ["sign", "verify", "generateKey", "importKey", "exportKey"]),
        ("RSA-PSS", ["sign", "verify", "generateKey", "importKey", "exportKey"]),
        ("RSA-OAEP", ["encrypt", "decrypt", "generateKey", "importKey", "exportKey"]),
        ("ECDSA", ["sign", "verify", "generateKey", "importKey", "exportKey"]),
        ("ECDH", ["deriveBits", "generateKey", "importKey", "exportKey"]),
        ("HMAC", ["sign", "verify", "generateKey", "importKey", "exportKey", "get key length"]),
        ("AES-CTR", ["encrypt", "decrypt", "generateKey", "importKey", "exportKey", "get key length"]),
        ("AES-CBC", ["encrypt", "decrypt", "generateKey", "importKey", "exportKey", "get key length"]),
        ("AES-GCM", ["encrypt", "decrypt", "generateKey", "importKey", "exportKey", "get key length"]),
        ("AES-KW", ["wrapKey", "unwrapKey", "generateKey", "importKey", "exportKey", "get key length"]),
        ("HKDF", ["deriveBits", "importKey", "get key length"]),
        ("PBKDF2", ["deriveBits", "importKey", "get key length"]),
        ("SHA-1", ["digest"]),
        ("SHA-256", ["digest"]),
        ("SHA-384", ["digest"]),
        ("SHA-512", ["digest"]),
    ];

    /// <summary>"Normalize an algorithm" (§18.4) for <paramref name="operation"/>.</summary>
    /// <exception cref="WebDomException"><c>NotSupportedError</c> when no registered algorithm of that name supports the operation.</exception>
    internal static NormalizedAlgorithm Normalize(Union<object, string> identifier, string operation)
    {
        ParamBag bag;
        string name;
        if (identifier.Is2)
        {
            name = identifier.As2();
            bag = ParamBag.Empty;
        }
        else
        {
            bag = ParamBag.From(identifier.As1());
            name = bag.Name ?? throw WebErrors.TypeError("Algorithm: Required member 'name' is undefined.");
        }

        foreach ((string registered, string[] ops) in Registry)
        {
            if (string.Equals(registered, name, StringComparison.OrdinalIgnoreCase) && Array.IndexOf(ops, operation) >= 0)
            {
                return new NormalizedAlgorithm(registered, bag);
            }
        }

        throw WebErrors.Dom("Unrecognized or unsupported algorithm name '" + name + "' for operation '" + operation + "'.", "NotSupportedError");
    }

    internal static bool IsRegistered(string name, string operation)
    {
        foreach ((string registered, string[] ops) in Registry)
        {
            if (registered == name && Array.IndexOf(ops, operation) >= 0)
            {
                return true;
            }
        }

        return false;
    }
}
