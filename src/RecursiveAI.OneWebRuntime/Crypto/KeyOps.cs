using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>Key generation, import and export (Web Cryptography API §14.3.4–§14.3.10 and the per-algorithm sections).</summary>
internal static class KeyOps
{
    private static readonly string[] SymmetricCipherUsages = ["encrypt", "decrypt", "wrapKey", "unwrapKey"];
    private static readonly string[] WrapOnlyUsages = ["wrapKey", "unwrapKey"];
    private static readonly string[] MacUsages = ["sign", "verify"];
    private static readonly string[] DeriveUsages = ["deriveKey", "deriveBits"];

    private static WebDomException Syntax(string message) => (WebDomException)WebErrors.Dom(message, "SyntaxError");

    private static WebDomException Data(string message) => (WebDomException)WebErrors.Dom(message, "DataError");

    private static WebDomException Access(string message) => (WebDomException)WebErrors.Dom(message, "InvalidAccessError");

    private static void RequireSubset(IEnumerable<string> usages, string[] allowed)
    {
        foreach (string u in usages)
        {
            if (Array.IndexOf(allowed, u) < 0)
            {
                throw Syntax("Unsupported key usage '" + u + "' for this algorithm.");
            }
        }
    }

    private static string[] Distinct(IEnumerable<string> usages) => [.. new HashSet<string>(usages, StringComparer.Ordinal)];

    // ---- generateKey ------------------------------------------------------------------------------------------------------

    internal static object Generate(NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        switch (alg.Name)
        {
            case "AES-CTR" or "AES-CBC" or "AES-GCM" or "AES-KW":
                {
                    RequireSubset(usages, alg.Name == "AES-KW" ? WrapOnlyUsages : SymmetricCipherUsages);
                    uint length = alg.Params.UInt("length");
                    if (length is not (128 or 192 or 256))
                    {
                        throw Primitives.OperationError("AES key length must be 128, 192 or 256 bits.");
                    }

                    if (usages.Length == 0)
                    {
                        throw Syntax("Usages cannot be empty when creating a key.");
                    }

                    return MakeAes(alg.Name, RandomNumberGenerator.GetBytes((int)length / 8), extractable, usages);
                }

            case "HMAC":
                {
                    RequireSubset(usages, MacUsages);
                    string hash = alg.Params.Hash();
                    uint bits = alg.Params.OptionalUInt("length") ?? (uint)Primitives.HmacBlockBits(hash);
                    if (bits == 0)
                    {
                        throw Primitives.OperationError("HMAC key length must not be zero.");
                    }

                    if (usages.Length == 0)
                    {
                        throw Syntax("Usages cannot be empty when creating a key.");
                    }

                    byte[] key = RandomNumberGenerator.GetBytes((int)((bits + 7) / 8));
                    ClearTrailingBits(key, bits);
                    return MakeHmac(key, bits, hash, extractable, usages);
                }

            case "RSASSA-PKCS1-v1_5" or "RSA-PSS" or "RSA-OAEP":
                return GenerateRsa(alg, extractable, usages);
            case "ECDSA" or "ECDH":
                return GenerateEc(alg, extractable, usages);
            default:
                throw Primitives.NotSupported("Unsupported algorithm " + alg.Name + " for generateKey.");
        }
    }

    private static void ClearTrailingBits(byte[] key, uint bits)
    {
        if (bits % 8 != 0 && key.Length > 0)
        {
            key[^1] &= (byte)(0xFF << (8 - (int)(bits % 8)));
        }
    }

    private static CryptoKey MakeAes(string name, byte[] key, bool extractable, IEnumerable<string> usages) =>
        CryptoKey.Make(KeyType.Secret, extractable, new AesKeyAlgorithm { Name = name, Length = (ushort)(key.Length * 8) }, usages, new KeyMaterial { Secret = key });

    private static CryptoKey MakeHmac(byte[] key, uint bits, string hash, bool extractable, IEnumerable<string> usages) =>
        CryptoKey.Make(KeyType.Secret, extractable, new HmacKeyAlgorithm { Name = "HMAC", Hash = new KeyAlgorithm { Name = hash }, Length = bits }, usages, new KeyMaterial { Secret = key });

    private static string[] RsaPublicUsages(string name) => name == "RSA-OAEP" ? ["encrypt", "wrapKey"] : ["verify"];

    private static string[] RsaPrivateUsages(string name) => name == "RSA-OAEP" ? ["decrypt", "unwrapKey"] : ["sign"];

    private static CryptoKeyPair GenerateRsa(NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        RequireSubset(usages, [.. RsaPublicUsages(alg.Name), .. RsaPrivateUsages(alg.Name)]);
        string hash = alg.Params.Hash();
        uint modulus = alg.Params.UInt("modulusLength");
        byte[] exponent = alg.Params.Bytes("publicExponent");
        string[] privateUsages = [.. Distinct(usages)];
        privateUsages = Array.FindAll(privateUsages, u => Array.IndexOf(RsaPrivateUsages(alg.Name), u) >= 0);
        if (privateUsages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        if (!IsExponent65537(exponent))
        {
            throw Primitives.NotSupported("Only the public exponent 65537 is supported on this platform.");
        }

        if (modulus < 512 || modulus > 16384)
        {
            throw Primitives.OperationError("The modulus length must be between 512 and 16384 bits.");
        }

        RSAParameters pair;
        try
        {
            using var rsa = RSA.Create((int)modulus);
            pair = rsa.ExportParameters(true);
        }
        catch (CryptographicException)
        {
            throw Primitives.OperationError("The operation failed for an operation-specific reason");
        }

        return new CryptoKeyPair
        {
            PublicKey = MakeRsa(alg.Name, hash, pair, isPrivate: false, extractable: true, usages: Array.FindAll(Distinct(usages), u => Array.IndexOf(RsaPublicUsages(alg.Name), u) >= 0)),
            PrivateKey = MakeRsa(alg.Name, hash, pair, isPrivate: true, extractable, privateUsages),
        };
    }

    private static bool IsExponent65537(byte[] e)
    {
        int i = 0;
        while (i < e.Length && e[i] == 0)
        {
            i++;
        }

        return e.Length - i == 3 && e[i] == 1 && e[i + 1] == 0 && e[i + 2] == 1;
    }

    private static CryptoKey MakeRsa(string name, string hash, RSAParameters p, bool isPrivate, bool extractable, IEnumerable<string> usages)
    {
        RSAParameters stored = isPrivate ? p : new RSAParameters { Modulus = p.Modulus, Exponent = p.Exponent };
        var algorithm = new RsaHashedKeyAlgorithm
        {
            Name = name,
            ModulusLength = (uint)(p.Modulus!.Length * 8),
            PublicExponent = p.Exponent!,
            Hash = new KeyAlgorithm { Name = hash },
        };
        return CryptoKey.Make(isPrivate ? KeyType.Private : KeyType.Public, extractable, algorithm, usages, new KeyMaterial { Rsa = stored });
    }

    private static CryptoKeyPair GenerateEc(NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        string[] publicUsages = alg.Name == "ECDSA" ? ["verify"] : [];
        string[] privateAllowed = alg.Name == "ECDSA" ? ["sign"] : DeriveUsages;
        RequireSubset(usages, [.. publicUsages, .. privateAllowed]);
        string curve = alg.Params.Text("namedCurve");
        ECCurve ecCurve = Primitives.Curve(curve);
        string[] privateUsages = Array.FindAll(Distinct(usages), u => Array.IndexOf(privateAllowed, u) >= 0);
        if (privateUsages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        ECParameters pair;
        try
        {
            using var ec = ECDsa.Create(ecCurve);
            pair = ec.ExportParameters(true);
        }
        catch (CryptographicException)
        {
            throw Primitives.OperationError("The operation failed for an operation-specific reason");
        }

        return new CryptoKeyPair
        {
            PublicKey = MakeEc(alg.Name, curve, pair, isPrivate: false, extractable: true, Array.FindAll(Distinct(usages), u => Array.IndexOf(publicUsages, u) >= 0)),
            PrivateKey = MakeEc(alg.Name, curve, pair, isPrivate: true, extractable, privateUsages),
        };
    }

    private static CryptoKey MakeEc(string name, string curve, ECParameters p, bool isPrivate, bool extractable, IEnumerable<string> usages)
    {
        ECParameters stored = isPrivate ? p : new ECParameters { Curve = Primitives.Curve(curve), Q = p.Q };
        return CryptoKey.Make(isPrivate ? KeyType.Private : KeyType.Public, extractable, new EcKeyAlgorithm { Name = name, NamedCurve = curve }, usages, new KeyMaterial { Ec = stored });
    }

    // ---- importKey --------------------------------------------------------------------------------------------------------

    internal static CryptoKey Import(KeyFormat format, object keyData, NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        JsonWebKey? jwk = null;
        byte[]? bytes = null;
        if (format == KeyFormat.Jwk)
        {
            jwk = keyData switch
            {
                JsonWebKey j => j,
                IReadOnlyDictionary<string, object?> d => Jwk.FromBag(d),
                _ => throw WebErrors.TypeError("The key data must be a JsonWebKey dictionary for format 'jwk'."),
            };
        }
        else
        {
            bytes = BufferBytes.Copy(keyData, "keyData");
        }

        switch (alg.Name)
        {
            case "AES-CTR" or "AES-CBC" or "AES-GCM" or "AES-KW":
                return ImportAes(format, jwk, bytes, alg, extractable, usages);
            case "HMAC":
                return ImportHmac(format, jwk, bytes, alg, extractable, usages);
            case "HKDF" or "PBKDF2":
                if (format != KeyFormat.Raw)
                {
                    throw Primitives.NotSupported("Unsupported import key format for " + alg.Name + ".");
                }

                if (extractable)
                {
                    throw Syntax("The extractable parameter must be false for " + alg.Name + " keys.");
                }

                RequireSubset(usages, DeriveUsages);
                if (usages.Length == 0)
                {
                    throw Syntax("Usages cannot be empty when creating a key.");
                }

                return CryptoKey.Make(KeyType.Secret, false, new KeyAlgorithm { Name = alg.Name }, usages, new KeyMaterial { Secret = bytes! });
            case "RSASSA-PKCS1-v1_5" or "RSA-PSS" or "RSA-OAEP":
                return ImportRsa(format, jwk, bytes, alg, extractable, usages);
            case "ECDSA" or "ECDH":
                return ImportEc(format, jwk, bytes, alg, extractable, usages);
            default:
                throw Primitives.NotSupported("Unsupported algorithm " + alg.Name + " for importKey.");
        }
    }

    private static string AesJwkName(string name, int bits) => name switch
    {
        "AES-CTR" => "A" + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + "CTR",
        "AES-CBC" => "A" + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + "CBC",
        "AES-GCM" => "A" + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + "GCM",
        _ => "A" + bits.ToString(System.Globalization.CultureInfo.InvariantCulture) + "KW",
    };

    private static string HmacJwkName(string hash) => hash switch { "SHA-1" => "HS1", "SHA-256" => "HS256", "SHA-384" => "HS384", _ => "HS512" };

    private static string RsaJwkName(string name, string hash)
    {
        string n = hash switch { "SHA-1" => "1", "SHA-256" => "256", "SHA-384" => "384", _ => "512" };
        return name switch
        {
            "RSA-OAEP" => hash == "SHA-1" ? "RSA-OAEP" : "RSA-OAEP-" + n,
            "RSA-PSS" => "PS" + n,
            _ => "RS" + n,
        };
    }

    /// <summary>JWK checks shared by every algorithm (§14.3.9 step "jwk": use, key_ops, ext).</summary>
    private static void CheckJwkCommon(JsonWebKey jwk, string expectedKty, string expectedUse, string[] usages, bool extractable)
    {
        if (jwk.Kty != expectedKty)
        {
            throw Data("The JWK 'kty' member was not '" + expectedKty + "'.");
        }

        if (usages.Length > 0 && jwk.Use is not null && jwk.Use != expectedUse)
        {
            throw Data("The JWK 'use' member was not '" + expectedUse + "'.");
        }

        if (jwk.Key_ops is { } ops)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string op in ops)
            {
                if (!seen.Add(op))
                {
                    throw Data("The JWK 'key_ops' member has a duplicate value.");
                }
            }

            foreach (string u in usages)
            {
                if (!seen.Contains(u))
                {
                    throw Data("The JWK 'key_ops' member does not include the requested usages.");
                }
            }
        }

        if (jwk.Ext == false && extractable)
        {
            throw Data("The JWK 'ext' member was false but the extractable parameter was true.");
        }
    }

    private static CryptoKey ImportAes(KeyFormat format, JsonWebKey? jwk, byte[]? bytes, NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        RequireSubset(usages, alg.Name == "AES-KW" ? WrapOnlyUsages : SymmetricCipherUsages);
        byte[] key;
        switch (format)
        {
            case KeyFormat.Raw:
                key = bytes!;
                break;
            case KeyFormat.Jwk:
                CheckJwkCommon(jwk!, "oct", "enc", usages, extractable);
                key = Jwk.Decode(jwk!.K ?? throw Data("The JWK 'k' member is missing."));
                if (jwk.Alg is { } a && a != AesJwkName(alg.Name, key.Length * 8))
                {
                    throw Data("The JWK 'alg' member was inconsistent with that specified by the Web Crypto call.");
                }

                break;
            default:
                throw Primitives.NotSupported("Unsupported import key format for " + alg.Name + ".");
        }

        if (key.Length is not (16 or 24 or 32))
        {
            throw Data("Invalid AES key length: " + (key.Length * 8).ToString(System.Globalization.CultureInfo.InvariantCulture) + " bits.");
        }

        if (usages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        return MakeAes(alg.Name, key, extractable, usages);
    }

    private static CryptoKey ImportHmac(KeyFormat format, JsonWebKey? jwk, byte[]? bytes, NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        RequireSubset(usages, MacUsages);
        string hash = alg.Params.Hash();
        byte[] key;
        switch (format)
        {
            case KeyFormat.Raw:
                key = bytes!;
                break;
            case KeyFormat.Jwk:
                CheckJwkCommon(jwk!, "oct", "sig", usages, extractable);
                key = Jwk.Decode(jwk!.K ?? throw Data("The JWK 'k' member is missing."));
                if (jwk.Alg is { } a && a != HmacJwkName(hash))
                {
                    throw Data("The JWK 'alg' member was inconsistent with that specified by the Web Crypto call.");
                }

                break;
            default:
                throw Primitives.NotSupported("Unsupported import key format for HMAC.");
        }

        uint bits = (uint)key.Length * 8;
        if (bits == 0)
        {
            throw Data("HMAC key data must not be empty.");
        }

        if (alg.Params.OptionalUInt("length") is { } length)
        {
            if (length > bits || length + 8 <= bits)
            {
                throw Data("The length provided for HMAC import does not match the key data.");
            }

            bits = length;
            ClearTrailingBits(key = key.AsSpan(0, (int)((length + 7) / 8)).ToArray(), length);
        }

        if (usages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        return MakeHmac(key, bits, hash, extractable, usages);
    }

    private static CryptoKey ImportRsa(KeyFormat format, JsonWebKey? jwk, byte[]? bytes, NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        string hash = alg.Params.Hash();
        string[] pub = RsaPublicUsages(alg.Name);
        string[] priv = RsaPrivateUsages(alg.Name);
        RSAParameters p;
        bool isPrivate;
        switch (format)
        {
            case KeyFormat.Spki:
                RequireSubset(usages, pub);
                p = ImportRsaDer(bytes!, isPrivate: false);
                isPrivate = false;
                break;
            case KeyFormat.Pkcs8:
                RequireSubset(usages, priv);
                p = ImportRsaDer(bytes!, isPrivate: true);
                isPrivate = true;
                break;
            case KeyFormat.Jwk:
                {
                    isPrivate = jwk!.D is not null;
                    RequireSubset(usages, isPrivate ? priv : pub);
                    CheckJwkCommon(jwk, "RSA", alg.Name == "RSA-OAEP" ? "enc" : "sig", usages, extractable);
                    if (jwk.Alg is { } a && a != RsaJwkName(alg.Name, hash))
                    {
                        throw Data("The JWK 'alg' member was inconsistent with that specified by the Web Crypto call.");
                    }

                    p = Jwk.ToRsa(jwk);
                    break;
                }

            default:
                throw Primitives.NotSupported("Unsupported import key format for " + alg.Name + ".");
        }

        if (isPrivate && usages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        // The BCL validates the numbers when the key is first used; checking a private key now reports DataError at import, as the spec asks.
        using (Primitives.NewRsa(p))
        {
        }

        return MakeRsa(alg.Name, hash, p, isPrivate, extractable, usages);
    }

    private static RSAParameters ImportRsaDer(byte[] der, bool isPrivate)
    {
        using var rsa = RSA.Create();
        try
        {
            if (isPrivate)
            {
                rsa.ImportPkcs8PrivateKey(der, out _);
            }
            else
            {
                rsa.ImportSubjectPublicKeyInfo(der, out _);
            }

            return rsa.ExportParameters(isPrivate);
        }
        catch (CryptographicException)
        {
            throw Data("The key data is not a valid " + (isPrivate ? "PKCS #8" : "SubjectPublicKeyInfo") + " RSA key.");
        }
    }

    private static CryptoKey ImportEc(KeyFormat format, JsonWebKey? jwk, byte[]? bytes, NormalizedAlgorithm alg, bool extractable, string[] usages)
    {
        string curve = alg.Params.Text("namedCurve");
        ECCurve ecCurve = Primitives.Curve(curve);
        string[] pub = alg.Name == "ECDSA" ? ["verify"] : [];
        string[] priv = alg.Name == "ECDSA" ? ["sign"] : DeriveUsages;
        ECParameters p;
        bool isPrivate;
        switch (format)
        {
            case KeyFormat.Raw:
                {
                    RequireSubset(usages, pub);
                    int size = Primitives.FieldBytes(curve);
                    if (bytes!.Length != 1 + 2 * size || bytes[0] != 4)
                    {
                        throw Data("The EC public key must be an uncompressed point.");
                    }

                    p = new ECParameters { Curve = ecCurve, Q = new ECPoint { X = bytes[1..(1 + size)], Y = bytes[(1 + size)..] } };
                    isPrivate = false;
                    break;
                }

            case KeyFormat.Spki:
                RequireSubset(usages, pub);
                p = ImportEcDer(bytes!, isPrivate: false, curve);
                isPrivate = false;
                break;
            case KeyFormat.Pkcs8:
                RequireSubset(usages, priv);
                p = ImportEcDer(bytes!, isPrivate: true, curve);
                isPrivate = true;
                break;
            case KeyFormat.Jwk:
                {
                    isPrivate = jwk!.D is not null;
                    RequireSubset(usages, isPrivate ? priv : pub);
                    CheckJwkCommon(jwk, "EC", alg.Name == "ECDSA" ? "sig" : "enc", usages, extractable);
                    if (jwk.Crv != curve)
                    {
                        throw Data("The JWK 'crv' member was not '" + curve + "'.");
                    }

                    p = Jwk.ToEc(jwk, curve);
                    break;
                }

            default:
                throw Primitives.NotSupported("Unsupported import key format for " + alg.Name + ".");
        }

        if (isPrivate && usages.Length == 0)
        {
            throw Syntax("Usages cannot be empty when creating a key.");
        }

        using (Primitives.NewEcdsa(p))
        {
        }

        return MakeEc(alg.Name, curve, p, isPrivate, extractable, usages);
    }

    private static ECParameters ImportEcDer(byte[] der, bool isPrivate, string curve)
    {
        using var ec = ECDsa.Create();
        ECParameters p;
        try
        {
            if (isPrivate)
            {
                ec.ImportPkcs8PrivateKey(der, out _);
            }
            else
            {
                ec.ImportSubjectPublicKeyInfo(der, out _);
            }

            p = ec.ExportParameters(isPrivate);
        }
        catch (CryptographicException)
        {
            throw Data("The key data is not a valid " + (isPrivate ? "PKCS #8" : "SubjectPublicKeyInfo") + " EC key.");
        }

        if (Primitives.CurveName(p.Curve) != curve)
        {
            throw Data("The key's named curve does not match the algorithm's.");
        }

        return p;
    }

    // ---- exportKey --------------------------------------------------------------------------------------------------------

    /// <summary>"Export a key" (§14.3.10): the bytes for raw, spki and pkcs8, a <see cref="JsonWebKey"/> for jwk.</summary>
    internal static Union<Memory<byte>, JsonWebKey> Export(KeyFormat format, CryptoKey key)
    {
        if (!Algorithms.IsRegistered(key.AlgorithmName, "exportKey"))
        {
            throw Primitives.NotSupported("The algorithm " + key.AlgorithmName + " does not support exportKey.");
        }

        if (!key.Extractable)
        {
            throw Access("key is not extractable");
        }

        KeyMaterial m = key.Material;
        switch (format)
        {
            case KeyFormat.Raw:
                if (m.Secret is { } secret)
                {
                    return new Union<Memory<byte>, JsonWebKey>((Memory<byte>)secret.AsSpan().ToArray());
                }

                if (m.Ec is { } ecPublic && key.Type == KeyType.Public)
                {
                    int size = ecPublic.Q.X!.Length;
                    byte[] point = new byte[1 + 2 * size];
                    point[0] = 4;
                    ecPublic.Q.X.CopyTo(point, 1);
                    ecPublic.Q.Y.AsSpan().CopyTo(point.AsSpan(1 + size));
                    return new Union<Memory<byte>, JsonWebKey>((Memory<byte>)point);
                }

                throw Access("Unable to export a raw " + key.Type.ToIdlString() + " key");
            case KeyFormat.Spki:
                if (key.Type != KeyType.Public)
                {
                    throw Access("Unable to export a " + key.Type.ToIdlString() + " key as SPKI");
                }

                return new Union<Memory<byte>, JsonWebKey>((Memory<byte>)ExportDer(m, isPrivate: false));
            case KeyFormat.Pkcs8:
                if (key.Type != KeyType.Private)
                {
                    throw Access("Unable to export a " + key.Type.ToIdlString() + " key as PKCS #8");
                }

                return new Union<Memory<byte>, JsonWebKey>((Memory<byte>)ExportDer(m, isPrivate: true));
            case KeyFormat.Jwk:
                return new Union<Memory<byte>, JsonWebKey>(Jwk.FromKey(key));
            default:
                throw Primitives.NotSupported("Unsupported export key format.");
        }
    }

    private static byte[] ExportDer(KeyMaterial m, bool isPrivate)
    {
        try
        {
            if (m.Rsa is { } rsaParams)
            {
                using RSA rsa = Primitives.NewRsa(rsaParams);
                return isPrivate ? rsa.ExportPkcs8PrivateKey() : rsa.ExportSubjectPublicKeyInfo();
            }

            using ECDsa ec = Primitives.NewEcdsa(m.Ec!.Value);
            return isPrivate ? ec.ExportPkcs8PrivateKey() : ec.ExportSubjectPublicKeyInfo();
        }
        catch (CryptographicException)
        {
            throw Primitives.OperationError("The operation failed for an operation-specific reason");
        }
    }

    // ---- get key length -------------------------------------------------------------------------------------------------------

    /// <summary>The length in bits a derived key of this algorithm needs, or null for algorithms that take any length (HKDF, PBKDF2).</summary>
    internal static uint? GetKeyLength(NormalizedAlgorithm alg)
    {
        switch (alg.Name)
        {
            case "AES-CTR" or "AES-CBC" or "AES-GCM" or "AES-KW":
                {
                    uint length = alg.Params.UInt("length");
                    return length is 128 or 192 or 256 ? length : throw Primitives.OperationError("AES key length must be 128, 192 or 256 bits.");
                }

            case "HMAC":
                {
                    if (alg.Params.OptionalUInt("length") is { } l)
                    {
                        return l == 0 ? throw WebErrors.TypeError("The HMAC key length must be greater than zero.") : l;
                    }

                    return (uint)Primitives.HmacBlockBits(alg.Params.Hash());
                }

            case "HKDF" or "PBKDF2":
                return null;
            default:
                throw Primitives.NotSupported("The algorithm " + alg.Name + " cannot be used for a derived key.");
        }
    }
}

/// <summary>JSON Web Key conversion (RFC 7517, RFC 7518) for the algorithms above, with bounded, non-reflective JSON handling.</summary>
internal static class Jwk
{
    private const int MaxJsonBytes = 1 << 20;

    private static WebDomException Data(string message) => (WebDomException)WebErrors.Dom(message, "DataError");

    internal static string Encode(ReadOnlySpan<byte> bytes) => Base64Url.EncodeToString(bytes);

    internal static byte[] Decode(string value)
    {
        try
        {
            return Base64Url.DecodeFromChars(value);
        }
        catch (FormatException)
        {
            throw Data("The JWK member is not valid base64url.");
        }
    }

    private static byte[] Padded(string? value, int size, string name)
    {
        byte[] raw = Decode(value ?? throw Data("The JWK '" + name + "' member is missing."));
        int start = 0;
        while (raw.Length - start > size && raw[start] == 0)
        {
            start++;
        }

        if (raw.Length - start > size)
        {
            throw Data("The JWK '" + name + "' member is too long.");
        }

        byte[] result = new byte[size];
        raw.AsSpan(start).CopyTo(result.AsSpan(size - (raw.Length - start)));
        return result;
    }

    internal static RSAParameters ToRsa(JsonWebKey jwk)
    {
        byte[] n = Decode(jwk.N ?? throw Data("The JWK 'n' member is missing."));
        byte[] e = Decode(jwk.E ?? throw Data("The JWK 'e' member is missing."));
        n = TrimLeadingZeros(n);
        e = TrimLeadingZeros(e);
        if (jwk.D is null)
        {
            return new RSAParameters { Modulus = n, Exponent = e };
        }

        if (jwk.P is null || jwk.Q is null || jwk.Dp is null || jwk.Dq is null || jwk.Qi is null)
        {
            throw Data("The JWK is a private RSA key without its CRT parameters.");
        }

        int half = (n.Length + 1) / 2;
        return new RSAParameters
        {
            Modulus = n,
            Exponent = e,
            D = Padded(jwk.D, n.Length, "d"),
            P = Padded(jwk.P, half, "p"),
            Q = Padded(jwk.Q, half, "q"),
            DP = Padded(jwk.Dp, half, "dp"),
            DQ = Padded(jwk.Dq, half, "dq"),
            InverseQ = Padded(jwk.Qi, half, "qi"),
        };
    }

    private static byte[] TrimLeadingZeros(byte[] value)
    {
        int i = 0;
        while (i < value.Length - 1 && value[i] == 0)
        {
            i++;
        }

        return value.AsSpan(i).ToArray();
    }

    internal static ECParameters ToEc(JsonWebKey jwk, string curve)
    {
        int size = Primitives.FieldBytes(curve);
        var p = new ECParameters
        {
            Curve = Primitives.Curve(curve),
            Q = new ECPoint { X = Padded(jwk.X, size, "x"), Y = Padded(jwk.Y, size, "y") },
        };
        if (jwk.D is not null)
        {
            p.D = Padded(jwk.D, size, "d");
        }

        return p;
    }

    internal static JsonWebKey FromBag(IReadOnlyDictionary<string, object?> d)
    {
        static string? S(IReadOnlyDictionary<string, object?> b, string k) => b.TryGetValue(k, out object? v) ? v as string : null;
        List<string>? ops = null;
        if (d.TryGetValue("key_ops", out object? o) && o is IEnumerable<object?> list)
        {
            ops = [];
            foreach (object? item in list)
            {
                ops.Add(item as string ?? throw Data("The JWK 'key_ops' member must hold strings."));
            }
        }

        return new JsonWebKey
        {
            Kty = S(d, "kty"), Use = S(d, "use"), Key_ops = ops, Alg = S(d, "alg"),
            Ext = d.TryGetValue("ext", out object? e) ? e as bool? : null,
            Crv = S(d, "crv"), X = S(d, "x"), Y = S(d, "y"), D = S(d, "d"), N = S(d, "n"), E = S(d, "e"),
            P = S(d, "p"), Q = S(d, "q"), Dp = S(d, "dp"), Dq = S(d, "dq"), Qi = S(d, "qi"), K = S(d, "k"),
        };
    }

    internal static JsonWebKey FromKey(CryptoKey key)
    {
        KeyMaterial m = key.Material;
        IReadOnlyList<string> ops = key.UsageList;
        if (m.Secret is { } secret)
        {
            string alg = key.KeyAlgorithmInfo switch
            {
                AesKeyAlgorithm aes => aes.Name switch
                {
                    "AES-CTR" => "A" + aes.Length + "CTR",
                    "AES-CBC" => "A" + aes.Length + "CBC",
                    "AES-GCM" => "A" + aes.Length + "GCM",
                    _ => "A" + aes.Length + "KW",
                },
                HmacKeyAlgorithm h => h.Hash.Name switch { "SHA-1" => "HS1", "SHA-256" => "HS256", "SHA-384" => "HS384", _ => "HS512" },
                _ => throw Primitives.NotSupported("Unsupported key for JWK export."),
            };
            return new JsonWebKey { Kty = "oct", K = Encode(secret), Alg = alg, Key_ops = ops, Ext = key.Extractable };
        }

        if (m.Rsa is { } r && key.KeyAlgorithmInfo is RsaHashedKeyAlgorithm ra)
        {
            string n = ra.Hash.Name switch { "SHA-1" => "1", "SHA-256" => "256", "SHA-384" => "384", _ => "512" };
            string alg = ra.Name switch
            {
                "RSA-OAEP" => ra.Hash.Name == "SHA-1" ? "RSA-OAEP" : "RSA-OAEP-" + n,
                "RSA-PSS" => "PS" + n,
                _ => "RS" + n,
            };
            return new JsonWebKey
            {
                Kty = "RSA", Alg = alg, Key_ops = ops, Ext = key.Extractable,
                N = Encode(r.Modulus!), E = Encode(r.Exponent!),
                D = r.D is null ? null : Encode(r.D), P = r.P is null ? null : Encode(r.P), Q = r.Q is null ? null : Encode(r.Q),
                Dp = r.DP is null ? null : Encode(r.DP), Dq = r.DQ is null ? null : Encode(r.DQ), Qi = r.InverseQ is null ? null : Encode(r.InverseQ),
            };
        }

        if (m.Ec is { } ec && key.KeyAlgorithmInfo is EcKeyAlgorithm ea)
        {
            return new JsonWebKey
            {
                Kty = "EC", Crv = ea.NamedCurve, Key_ops = ops, Ext = key.Extractable,
                X = Encode(ec.Q.X!), Y = Encode(ec.Q.Y!), D = ec.D is null ? null : Encode(ec.D),
            };
        }

        throw Primitives.NotSupported("Unsupported key for JWK export.");
    }

    /// <summary>The UTF-8 JSON of a JWK, as <c>wrapKey</c> wraps it.</summary>
    internal static byte[] ToJson(JsonWebKey jwk)
    {
        using var stream = new System.IO.MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            void S(string name, string? value)
            {
                if (value is not null)
                {
                    w.WriteString(name, value);
                }
            }

            S("kty", jwk.Kty);
            S("use", jwk.Use);
            if (jwk.Key_ops is { } ops)
            {
                w.WriteStartArray("key_ops");
                foreach (string op in ops)
                {
                    w.WriteStringValue(op);
                }

                w.WriteEndArray();
            }

            S("alg", jwk.Alg);
            if (jwk.Ext is { } ext)
            {
                w.WriteBoolean("ext", ext);
            }

            S("crv", jwk.Crv); S("x", jwk.X); S("y", jwk.Y); S("d", jwk.D); S("n", jwk.N); S("e", jwk.E);
            S("p", jwk.P); S("q", jwk.Q); S("dp", jwk.Dp); S("dq", jwk.Dq); S("qi", jwk.Qi); S("k", jwk.K);
            w.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>Parses the JSON an unwrapped key holds into a <see cref="JsonWebKey"/>; anything else is a <c>DataError</c>.</summary>
    internal static JsonWebKey FromJson(byte[] utf8)
    {
        if (utf8.Length > MaxJsonBytes)
        {
            throw Data("The JWK is too large.");
        }

        var bag = new Dictionary<string, object?>(StringComparer.Ordinal);
        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 8 });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                throw Data("The unwrapped key is not a JSON object.");
            }

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                string name = reader.GetString()!;
                reader.Read();
                switch (reader.TokenType)
                {
                    case JsonTokenType.String:
                        bag[name] = reader.GetString();
                        break;
                    case JsonTokenType.True or JsonTokenType.False:
                        bag[name] = reader.GetBoolean();
                        break;
                    case JsonTokenType.StartArray:
                        var items = new List<object?>();
                        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                        {
                            items.Add(reader.TokenType == JsonTokenType.String ? reader.GetString() : null);
                        }

                        bag[name] = items;
                        break;
                    default:
                        reader.Skip();
                        break;
                }
            }
        }
        catch (JsonException)
        {
            throw Data("The unwrapped key is not valid JSON.");
        }

        return FromBag(bag);
    }
}
