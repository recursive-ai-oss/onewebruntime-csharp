using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>
/// <c>SubtleCrypto</c> (Web Cryptography API §14): the cryptographic operations. Every method returns a <see cref="Task{TResult}"/> that
/// completes in a task of the environment's event loop, so an <c>await</c> yields to the loop as <c>await subtle.digest(…)</c> does in a page;
/// the work itself runs on the loop thread (operations are short; an RSA key generation is the longest).
/// </summary>
/// <remarks>
/// Algorithms: SHA-1/256/384/512 (digest); HMAC; AES-CTR, AES-CBC, AES-GCM, AES-KW; RSASSA-PKCS1-v1_5, RSA-PSS, RSA-OAEP; ECDSA and ECDH on P-256,
/// P-384 and P-521; PBKDF2 and HKDF. Ed25519, X25519 and the post-quantum and SHA-3 families need primitives the BCL lacks on every target and
/// report <c>NotSupportedError</c>. Argument errors from the caller are rejected tasks, not exceptions thrown by the call.
/// Algorithm arguments are a name or a dictionary (<see cref="Algorithm"/> subclasses, or a string-keyed map as the bindings pass).
/// </remarks>
public partial class SubtleCrypto
{
    private readonly ScriptingContext? _context;

    internal SubtleCrypto(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    private Task<T> Run<T>(Func<T> operation)
    {
        // Completed inside a loop task, so continuations run there too: a script promise made from this task settles before the clock moves on.
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.None);
        T result = default!;
        Exception? error = null;
        try
        {
            // Arguments are read and copied now, as Web IDL requires; the result is delivered in a later task.
            result = operation();
        }
        catch (Exception e) when (e is DomException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            error = e;
        }

        ScriptingContext context = _context ?? throw new InvalidOperationException("This SubtleCrypto has no document.");
        context.Loop.QueueTask(TaskSource.Miscellaneous, () =>
        {
            if (error is not null)
            {
                completion.SetException(error);
            }
            else
            {
                completion.SetResult(result);
            }
        });
        return completion.Task;
    }

    private static Memory<byte> Mem(byte[] bytes) => bytes;

    private static string[] Usages(IReadOnlyList<KeyUsage> usages)
    {
        ArgumentNullException.ThrowIfNull(usages);
        var list = new string[usages.Count];
        for (int i = 0; i < list.Length; i++)
        {
            list[i] = usages[i].ToIdlString();
        }

        return list;
    }

    private static void CheckKey(CryptoKey key, string algorithmName, string usage)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.AlgorithmName != algorithmName)
        {
            throw (DomException)WebErrors.Dom("The requested operation is not valid for the provided key.", "InvalidAccessError");
        }

        if (usage.Length > 0 && !key.HasUsage(usage))
        {
            throw (DomException)WebErrors.Dom("The key does not support the '" + usage + "' operation.", "InvalidAccessError");
        }
    }

    private static void CheckType(CryptoKey key, KeyType type)
    {
        if (key.Type != type)
        {
            throw (DomException)WebErrors.Dom("The requested operation is not valid for a " + key.Type.ToIdlString() + " key.", "InvalidAccessError");
        }
    }

    private static byte[] Secret(CryptoKey key) => key.Material.Secret!;

    private static string HashOf(CryptoKey key) => key.KeyAlgorithmInfo switch
    {
        HmacKeyAlgorithm h => h.Hash.Name,
        RsaHashedKeyAlgorithm r => r.Hash.Name,
        _ => throw Primitives.NotSupported("The key has no hash."),
    };

    // ---- encrypt, decrypt ---------------------------------------------------------------------------------------------------

    /// <summary><c>encrypt(algorithm, key, data)</c> (§14.3.1): AES-CBC, AES-CTR, AES-GCM and RSA-OAEP. For AES-GCM the tag is appended to the ciphertext.</summary>
    /// <param name="algorithm">The algorithm with its parameters.</param>
    /// <param name="key">A key whose usages include <c>encrypt</c>.</param>
    /// <param name="data">A buffer source.</param>
    public virtual partial Task<Memory<byte>> Encrypt(Union<object, string> algorithm, CryptoKey key, object data) =>
        Run(() => Mem(Cipher("encrypt", algorithm, key, BufferBytes.Copy(data, "data"))));

    /// <summary><c>decrypt(algorithm, key, data)</c> (§14.3.2): the inverse of <see cref="Encrypt"/>; a failed integrity check is an <c>OperationError</c>.</summary>
    /// <param name="algorithm">The algorithm with its parameters.</param>
    /// <param name="key">A key whose usages include <c>decrypt</c>.</param>
    /// <param name="data">A buffer source.</param>
    public virtual partial Task<Memory<byte>> Decrypt(Union<object, string> algorithm, CryptoKey key, object data) =>
        Run(() => Mem(Cipher("decrypt", algorithm, key, BufferBytes.Copy(data, "data"))));

    private static byte[] Cipher(string operation, Union<object, string> algorithm, CryptoKey key, byte[] data)
    {
        NormalizedAlgorithm alg = Algorithms.Normalize(algorithm, operation);
        CheckKey(key, alg.Name, operation);
        bool encrypt = operation == "encrypt";
        switch (alg.Name)
        {
            case "AES-CBC":
                return Primitives.AesCbc(encrypt, Secret(key), alg.Params.Bytes("iv"), data);
            case "AES-CTR":
                return Primitives.AesCtr(Secret(key), alg.Params.Bytes("counter"), (int)Math.Min(alg.Params.UInt("length"), 1000), data);
            case "AES-GCM":
                return Primitives.AesGcm(encrypt, Secret(key), alg.Params.Bytes("iv"), alg.Params.OptionalBytes("additionalData"), (int)(alg.Params.OptionalUInt("tagLength") ?? 128), data);
            case "RSA-OAEP":
                CheckType(key, encrypt ? KeyType.Public : KeyType.Private);
                return Primitives.RsaOaep(encrypt, key.Material.Rsa!.Value, HashOf(key), alg.Params.OptionalBytes("label"), data);
            default:
                throw Primitives.NotSupported("Unsupported algorithm " + alg.Name);
        }
    }

    // ---- sign, verify, digest -----------------------------------------------------------------------------------------------

    /// <summary><c>sign(algorithm, key, data)</c> (§14.3.3): HMAC, ECDSA (signature as the fixed-size <c>r || s</c>), RSASSA-PKCS1-v1_5 and RSA-PSS.</summary>
    /// <param name="algorithm">The algorithm with its parameters.</param>
    /// <param name="key">A key whose usages include <c>sign</c>.</param>
    /// <param name="data">A buffer source.</param>
    public virtual partial Task<Memory<byte>> Sign(Union<object, string> algorithm, CryptoKey key, object data) =>
        Run(() =>
        {
            byte[] bytes = BufferBytes.Copy(data, "data");
            NormalizedAlgorithm alg = Algorithms.Normalize(algorithm, "sign");
            CheckKey(key, alg.Name, "sign");
            switch (alg.Name)
            {
                case "HMAC":
                    return Mem(Primitives.Hmac(HashOf(key), Secret(key), bytes));
                case "ECDSA":
                    CheckType(key, KeyType.Private);
                    return Mem(Primitives.EcdsaSign(key.Material.Ec!.Value, alg.Params.Hash(), bytes));
                default:
                    CheckType(key, KeyType.Private);
                    return Mem(Primitives.RsaSign(key.Material.Rsa!.Value, HashOf(key), alg.Name == "RSA-PSS", alg.Name == "RSA-PSS" ? (int)alg.Params.UInt("saltLength") : 0, bytes));
            }
        });

    /// <summary><c>verify(algorithm, key, signature, data)</c> (§14.3.4): true when the signature is valid; a malformed signature is simply false.</summary>
    /// <param name="algorithm">The algorithm with its parameters.</param>
    /// <param name="key">A key whose usages include <c>verify</c>.</param>
    /// <param name="signature">A buffer source.</param>
    /// <param name="data">A buffer source.</param>
    public virtual partial Task<bool> Verify(Union<object, string> algorithm, CryptoKey key, object signature, object data) =>
        Run(() =>
        {
            byte[] sig = BufferBytes.Copy(signature, "signature");
            byte[] bytes = BufferBytes.Copy(data, "data");
            NormalizedAlgorithm alg = Algorithms.Normalize(algorithm, "verify");
            CheckKey(key, alg.Name, "verify");
            switch (alg.Name)
            {
                case "HMAC":
                    return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Primitives.Hmac(HashOf(key), Secret(key), bytes), sig);
                case "ECDSA":
                    CheckType(key, KeyType.Public);
                    return Primitives.EcdsaVerify(key.Material.Ec!.Value, alg.Params.Hash(), sig, bytes);
                default:
                    CheckType(key, KeyType.Public);
                    return Primitives.RsaVerify(key.Material.Rsa!.Value, HashOf(key), alg.Name == "RSA-PSS", alg.Name == "RSA-PSS" ? (int)alg.Params.UInt("saltLength") : 0, sig, bytes);
            }
        });

    /// <summary><c>digest(algorithm, data)</c> (§14.3.5): SHA-1, SHA-256, SHA-384 or SHA-512.</summary>
    /// <param name="algorithm">The hash algorithm.</param>
    /// <param name="data">A buffer source.</param>
    public virtual partial Task<Memory<byte>> Digest(Union<object, string> algorithm, object data) =>
        Run(() =>
        {
            byte[] bytes = BufferBytes.Copy(data, "data");
            return Mem(Primitives.Digest(Algorithms.Normalize(algorithm, "digest").Name, bytes));
        });

    // ---- keys ---------------------------------------------------------------------------------------------------------------

    /// <summary><c>generateKey(algorithm, extractable, keyUsages)</c> (§14.3.6): a <see cref="CryptoKey"/> for symmetric algorithms, a <see cref="CryptoKeyPair"/> for RSA and EC.</summary>
    /// <param name="algorithm">The algorithm with its key-generation parameters.</param>
    /// <param name="extractable">Whether the (private) key may be exported.</param>
    /// <param name="keyUsages">What the key may be used for.</param>
    public virtual partial Task<Union<CryptoKey, CryptoKeyPair>> GenerateKey(Union<object, string> algorithm, bool extractable, IReadOnlyList<KeyUsage> keyUsages) =>
        Run(() =>
        {
            string[] usages = Usages(keyUsages);
            object made = KeyOps.Generate(Algorithms.Normalize(algorithm, "generateKey"), extractable, usages);
            return made is CryptoKeyPair pair ? new Union<CryptoKey, CryptoKeyPair>(pair) : new Union<CryptoKey, CryptoKeyPair>((CryptoKey)made);
        });

    /// <summary><c>importKey(format, keyData, algorithm, extractable, keyUsages)</c> (§14.3.9).</summary>
    /// <param name="format"><c>raw</c>, <c>spki</c>, <c>pkcs8</c> or <c>jwk</c>.</param>
    /// <param name="keyData">A buffer source, or a <see cref="JsonWebKey"/> for <c>jwk</c>.</param>
    /// <param name="algorithm">The algorithm the key will be used with.</param>
    /// <param name="extractable">Whether the key may be exported.</param>
    /// <param name="keyUsages">What the key may be used for.</param>
    public virtual partial Task<CryptoKey> ImportKey(KeyFormat format, object keyData, Union<object, string> algorithm, bool extractable, IReadOnlyList<KeyUsage> keyUsages) =>
        Run(() => KeyOps.Import(format, keyData, Algorithms.Normalize(algorithm, "importKey"), extractable, Usages(keyUsages)));

    /// <summary><c>exportKey(format, key)</c> (§14.3.10): the bytes for <c>raw</c>, <c>spki</c> and <c>pkcs8</c>, a <see cref="JsonWebKey"/> for <c>jwk</c>.</summary>
    /// <param name="format">The format.</param>
    /// <param name="key">An extractable key.</param>
    public virtual partial Task<Union<Memory<byte>, JsonWebKey>> ExportKey(KeyFormat format, CryptoKey key) =>
        Run(() => KeyOps.Export(format, key ?? throw new ArgumentNullException(nameof(key))));

    // ---- derivation ---------------------------------------------------------------------------------------------------------

    /// <summary><c>deriveBits(algorithm, baseKey, length)</c> (§14.3.8): ECDH, HKDF or PBKDF2.</summary>
    /// <param name="algorithm">The derivation algorithm with its parameters.</param>
    /// <param name="baseKey">A key whose usages include <c>deriveBits</c>.</param>
    /// <param name="length">How many bits to derive; null means all of an ECDH secret.</param>
    public virtual partial Task<Memory<byte>> DeriveBits(Union<object, string> algorithm, CryptoKey baseKey, uint? length) =>
        Run(() => Mem(Derive(algorithm, baseKey, length, "deriveBits")));

    /// <summary><c>deriveKey(algorithm, baseKey, derivedKeyType, extractable, keyUsages)</c> (§14.3.7).</summary>
    /// <param name="algorithm">The derivation algorithm with its parameters.</param>
    /// <param name="baseKey">A key whose usages include <c>deriveKey</c>.</param>
    /// <param name="derivedKeyType">The algorithm of the key to make, with its length.</param>
    /// <param name="extractable">Whether the new key may be exported.</param>
    /// <param name="keyUsages">What the new key may be used for.</param>
    public virtual partial Task<CryptoKey> DeriveKey(Union<object, string> algorithm, CryptoKey baseKey, Union<object, string> derivedKeyType, bool extractable, IReadOnlyList<KeyUsage> keyUsages) =>
        Run(() =>
        {
            string[] usages = Usages(keyUsages);
            NormalizedAlgorithm import = Algorithms.Normalize(derivedKeyType, "importKey");
            uint? length = KeyOps.GetKeyLength(Algorithms.Normalize(derivedKeyType, "get key length"));
            byte[] bits = Derive(algorithm, baseKey, length, "deriveKey");
            return KeyOps.Import(KeyFormat.Raw, bits, import, extractable, usages);
        });

    private static byte[] Derive(Union<object, string> algorithm, CryptoKey baseKey, uint? length, string usage)
    {
        NormalizedAlgorithm alg = Algorithms.Normalize(algorithm, "deriveBits");
        CheckKey(baseKey, alg.Name, usage);
        switch (alg.Name)
        {
            case "ECDH":
                {
                    CheckType(baseKey, KeyType.Private);
                    CryptoKey other = alg.Params.Key("public");
                    if (other.Type != KeyType.Public || other.AlgorithmName != "ECDH"
                        || ((EcKeyAlgorithm)other.KeyAlgorithmInfo).NamedCurve != ((EcKeyAlgorithm)baseKey.KeyAlgorithmInfo).NamedCurve)
                    {
                        throw (DomException)WebErrors.Dom("The public key is not a compatible ECDH public key.", "InvalidAccessError");
                    }

                    return Primitives.EcdhDerive(baseKey.Material.Ec!.Value, other.Material.Ec!.Value, length);
                }

            case "HKDF":
                return Primitives.Hkdf(Secret(baseKey), alg.Params.Bytes("salt"), alg.Params.Bytes("info"), alg.Params.Hash(), length ?? throw Primitives.OperationError("The length must not be null."));
            default:
                return Primitives.Pbkdf2(Secret(baseKey), alg.Params.Bytes("salt"), alg.Params.UInt("iterations"), alg.Params.Hash(), length ?? throw Primitives.OperationError("The length must not be null."));
        }
    }

    // ---- wrapping -----------------------------------------------------------------------------------------------------------

    /// <summary><c>wrapKey(format, key, wrappingKey, wrapAlgorithm)</c> (§14.3.11): exports <paramref name="key"/> and encrypts the result; a <c>jwk</c> is wrapped as its UTF-8 JSON.</summary>
    /// <param name="format">The export format.</param>
    /// <param name="key">The key to wrap; must be extractable.</param>
    /// <param name="wrappingKey">A key whose usages include <c>wrapKey</c>.</param>
    /// <param name="wrapAlgorithm">The wrapping algorithm (AES-KW, or a cipher that supports <c>encrypt</c>).</param>
    public virtual partial Task<Memory<byte>> WrapKey(KeyFormat format, CryptoKey key, CryptoKey wrappingKey, Union<object, string> wrapAlgorithm) =>
        Run(() =>
        {
            ArgumentNullException.ThrowIfNull(key);
            ArgumentNullException.ThrowIfNull(wrappingKey);
            bool kw = TryNormalize(wrapAlgorithm, "wrapKey", out NormalizedAlgorithm? alg);
            alg ??= Algorithms.Normalize(wrapAlgorithm, "encrypt");
            CheckKey(wrappingKey, alg.Name, "wrapKey");
            Union<Memory<byte>, JsonWebKey> exported = KeyOps.Export(format, key);
            byte[] bytes = exported.Is1 ? exported.As1().ToArray() : Jwk.ToJson(exported.As2());
            return Mem(kw ? Primitives.AesKwWrap(Secret(wrappingKey), bytes) : Cipher("encrypt", wrapAlgorithm, wrappingKey, bytes, skipUsage: true));
        });

    /// <summary><c>unwrapKey(format, wrappedKey, unwrappingKey, unwrapAlgorithm, unwrappedKeyAlgorithm, extractable, keyUsages)</c> (§14.3.12).</summary>
    /// <param name="format">The format of the key inside the wrapped bytes.</param>
    /// <param name="wrappedKey">A buffer source.</param>
    /// <param name="unwrappingKey">A key whose usages include <c>unwrapKey</c>.</param>
    /// <param name="unwrapAlgorithm">The algorithm that wrapped the key.</param>
    /// <param name="unwrappedKeyAlgorithm">The algorithm of the key being recovered.</param>
    /// <param name="extractable">Whether the recovered key may be exported.</param>
    /// <param name="keyUsages">What the recovered key may be used for.</param>
    public virtual partial Task<CryptoKey> UnwrapKey(KeyFormat format, object wrappedKey, CryptoKey unwrappingKey, Union<object, string> unwrapAlgorithm, Union<object, string> unwrappedKeyAlgorithm, bool extractable, IReadOnlyList<KeyUsage> keyUsages) =>
        Run(() =>
        {
            byte[] wrapped = BufferBytes.Copy(wrappedKey, "wrappedKey");
            ArgumentNullException.ThrowIfNull(unwrappingKey);
            string[] usages = Usages(keyUsages);
            NormalizedAlgorithm import = Algorithms.Normalize(unwrappedKeyAlgorithm, "importKey");
            bool kw = TryNormalize(unwrapAlgorithm, "unwrapKey", out NormalizedAlgorithm? alg);
            alg ??= Algorithms.Normalize(unwrapAlgorithm, "decrypt");
            CheckKey(unwrappingKey, alg.Name, "unwrapKey");
            byte[] plain = kw ? Primitives.AesKwUnwrap(Secret(unwrappingKey), wrapped) : Cipher("decrypt", unwrapAlgorithm, unwrappingKey, wrapped, skipUsage: true);
            object keyData = format == KeyFormat.Jwk ? Jwk.FromJson(plain) : plain;
            return KeyOps.Import(format, keyData, import, extractable, usages);
        });

    private static bool TryNormalize(Union<object, string> algorithm, string operation, out NormalizedAlgorithm? result)
    {
        try
        {
            result = Algorithms.Normalize(algorithm, operation);
            return true;
        }
        catch (DomException e) when (e.Name == "NotSupportedError")
        {
            result = null;
            return false;
        }
    }

    // Wrapping through a cipher needs the wrapKey/unwrapKey usage on the key, not encrypt/decrypt.
    private static byte[] Cipher(string operation, Union<object, string> algorithm, CryptoKey key, byte[] data, bool skipUsage)
    {
        if (!skipUsage)
        {
            return Cipher(operation, algorithm, key, data);
        }

        NormalizedAlgorithm alg = Algorithms.Normalize(algorithm, operation);
        CheckKey(key, alg.Name, "");
        bool encrypt = operation == "encrypt";
        if (alg.Name == "RSA-OAEP")
        {
            CheckType(key, encrypt ? KeyType.Public : KeyType.Private);
        }

        return alg.Name switch
        {
            "AES-CBC" => Primitives.AesCbc(encrypt, Secret(key), alg.Params.Bytes("iv"), data),
            "AES-CTR" => Primitives.AesCtr(Secret(key), alg.Params.Bytes("counter"), (int)Math.Min(alg.Params.UInt("length"), 1000), data),
            "AES-GCM" => Primitives.AesGcm(encrypt, Secret(key), alg.Params.Bytes("iv"), alg.Params.OptionalBytes("additionalData"), (int)(alg.Params.OptionalUInt("tagLength") ?? 128), data),
            "RSA-OAEP" => Primitives.RsaOaep(encrypt, key.Material.Rsa!.Value, HashOf(key), alg.Params.OptionalBytes("label"), data),
            _ => throw Primitives.NotSupported("Unsupported algorithm " + alg.Name),
        };
    }
}
