using System;
using System.Security.Cryptography;
using RecursiveAI.OneWebRuntime.Dom;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>The cryptographic operations themselves (Web Cryptography API §§20–31) over BCL primitives, on plain byte arrays.</summary>
/// <remarks>
/// Limits that come from the BCL, each reported as <c>OperationError</c> or <c>NotSupportedError</c> and listed in the crypto notes:
/// RSA keys use public exponent 65537; RSA-OAEP takes no label; RSA-PSS takes a salt as long
/// as the hash.
/// </remarks>
internal static class Primitives
{
    internal static DomException OperationError(string message) => (DomException)WebErrors.Dom(message, "OperationError");

    internal static DomException NotSupported(string message) => (DomException)WebErrors.Dom(message, "NotSupportedError");

    internal static HashAlgorithmName HashName(string normalized) => normalized switch
    {
        "SHA-1" => HashAlgorithmName.SHA1,
        "SHA-256" => HashAlgorithmName.SHA256,
        "SHA-384" => HashAlgorithmName.SHA384,
        "SHA-512" => HashAlgorithmName.SHA512,
        _ => throw NotSupported("Unsupported hash " + normalized),
    };

    internal static int HashBytes(string normalized) => normalized switch
    {
        "SHA-1" => 20,
        "SHA-256" => 32,
        "SHA-384" => 48,
        "SHA-512" => 64,
        _ => throw NotSupported("Unsupported hash " + normalized),
    };

    /// <summary>The block size HMAC uses for the hash, in bits (§29.4 generateKey default length).</summary>
    internal static int HmacBlockBits(string hash) => hash is "SHA-384" or "SHA-512" ? 1024 : 512;

    // ---- digest and HMAC ----------------------------------------------------------------------------------------------------

    // SHA-1 stays because the Web Cryptography API registers it for digest, HMAC, RSA and ECDSA; its weakness is the caller's choice.
#pragma warning disable CA5350
    internal static byte[] Digest(string hash, byte[] data) => hash switch
    {
        "SHA-1" => SHA1.HashData(data),
        "SHA-256" => SHA256.HashData(data),
        "SHA-384" => SHA384.HashData(data),
        "SHA-512" => SHA512.HashData(data),
        _ => throw NotSupported("Unsupported hash " + hash),
    };
#pragma warning restore CA5350

#pragma warning disable CA5350
    internal static byte[] Hmac(string hash, byte[] key, byte[] data) => hash switch
    {
        "SHA-1" => HMACSHA1.HashData(key, data),
        "SHA-256" => HMACSHA256.HashData(key, data),
        "SHA-384" => HMACSHA384.HashData(key, data),
        "SHA-512" => HMACSHA512.HashData(key, data),
        _ => throw NotSupported("Unsupported hash " + hash),
    };
#pragma warning restore CA5350

    // ---- AES ------------------------------------------------------------------------------------------------------------------

    private static Aes NewAes(byte[] key)
    {
        var aes = Aes.Create();
        try
        {
            aes.Key = key;
            return aes;
        }
        catch
        {
            aes.Dispose();
            throw;
        }
    }

    internal static byte[] AesCbc(bool encrypt, byte[] key, byte[] iv, byte[] data)
    {
        if (iv.Length != 16)
        {
            throw OperationError("The iv must contain 16 bytes.");
        }

        using Aes aes = NewAes(key);
        try
        {
            return encrypt ? aes.EncryptCbc(data, iv, PaddingMode.PKCS7) : aes.DecryptCbc(data, iv, PaddingMode.PKCS7);
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }
    }

    /// <summary>AES-CTR (§27.4): the counter block's low <paramref name="counterBits"/> bits count, wrapping around inside them.</summary>
    internal static byte[] AesCtr(byte[] key, byte[] counter, int counterBits, byte[] data)
    {
        if (counter.Length != 16)
        {
            throw OperationError("The counter must contain 16 bytes.");
        }

        if (counterBits is < 1 or > 128)
        {
            throw OperationError("The length must be between 1 and 128.");
        }

        long blocks = (data.Length + 15L) / 16;
        if (counterBits < 62 && blocks > (1L << counterBits))
        {
            throw OperationError("The data is too large for the counter length.");
        }

        using Aes aes = NewAes(key);
        byte[] block = (byte[])counter.Clone();
        byte[] output = new byte[data.Length];
        byte[] stream = new byte[16];
        for (int offset = 0; offset < data.Length; offset += 16)
        {
            aes.EncryptEcb(block, stream, PaddingMode.None);
            int n = Math.Min(16, data.Length - offset);
            for (int i = 0; i < n; i++)
            {
                output[offset + i] = (byte)(data[offset + i] ^ stream[i]);
            }

            IncrementCounter(block, counterBits);
        }

        return output;
    }

    // Adds one to the low `bits` bits of the big-endian block, leaving the other bits alone.
    private static void IncrementCounter(byte[] block, int bits)
    {
        int index = block.Length - 1;
        int remaining = bits;
        while (remaining > 0 && index >= 0)
        {
            int take = Math.Min(8, remaining);
            int mask = take == 8 ? 0xFF : (1 << take) - 1;
            int value = (block[index] & mask) + 1;
            block[index] = (byte)((block[index] & ~mask) | (value & mask));
            if (value <= mask)
            {
                return;
            }

            remaining -= take;
            index--;
        }
    }

    internal static byte[] AesGcm(bool encrypt, byte[] key, byte[] iv, byte[]? additionalData, int tagBits, byte[] data)
    {
        if (tagBits is not (32 or 64 or 96 or 104 or 112 or 120 or 128))
        {
            throw OperationError("Invalid AES-GCM tag length " + tagBits.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }

        int tagBytes = tagBits / 8;
        try
        {
            // The BCL takes a 12-byte iv and, depending on the platform, only some tag sizes (macOS: 16 bytes only), so anything else
            // goes through the managed GCM over the AES block cipher, which gives the same bytes (SP 800-38D §5.2.1).
            if (iv.Length != 12 || !System.Security.Cryptography.AesGcm.IsSupported || !SupportsTag(tagBytes))
            {
                return encrypt
                    ? GaloisCounterMode.Encrypt(key, iv, additionalData, tagBytes, data)
                    : GaloisCounterMode.Decrypt(key, iv, additionalData, tagBytes, data);
            }

            using var gcm = new AesGcm(key, tagBytes);
            if (encrypt)
            {
                byte[] result = new byte[data.Length + tagBytes];
                gcm.Encrypt(iv, data, result.AsSpan(0, data.Length), result.AsSpan(data.Length, tagBytes), additionalData);
                return result;
            }

            if (data.Length < tagBytes)
            {
                throw OperationError("The ciphertext is shorter than the authentication tag.");
            }

            int length = data.Length - tagBytes;
            byte[] plain = new byte[length];
            gcm.Decrypt(iv, data.AsSpan(0, length), data.AsSpan(length, tagBytes), plain, additionalData);
            return plain;
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }
    }

    // Asks the platform which tag sizes it takes (a KeySizes range) instead of assuming per operating system.
    private static bool SupportsTag(int tagBytes)
    {
        KeySizes? sizes = System.Security.Cryptography.AesGcm.TagByteSizes;
        return sizes is not null && tagBytes >= sizes.MinSize && tagBytes <= sizes.MaxSize
            && (sizes.SkipSize == 0 ? tagBytes == sizes.MinSize : (tagBytes - sizes.MinSize) % sizes.SkipSize == 0);
    }

    private static readonly byte[] KwIv = [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6];

    /// <summary>AES-KW wrap (RFC 3394 §2.2.1): the data must be a multiple of 8 bytes, at least 16.</summary>
    internal static byte[] AesKwWrap(byte[] key, byte[] data)
    {
        if (data.Length % 8 != 0 || data.Length < 16)
        {
            throw OperationError("The data to wrap must be a multiple of 8 bytes and at least 16 bytes long.");
        }

        int n = data.Length / 8;
        using Aes aes = NewAes(key);
        byte[] a = (byte[])KwIv.Clone();
        byte[] r = (byte[])data.Clone();
        byte[] block = new byte[16];
        byte[] outBlock = new byte[16];
        for (int j = 0; j <= 5; j++)
        {
            for (int i = 1; i <= n; i++)
            {
                Buffer.BlockCopy(a, 0, block, 0, 8);
                Buffer.BlockCopy(r, (i - 1) * 8, block, 8, 8);
                aes.EncryptEcb(block, outBlock, PaddingMode.None);
                long t = (long)n * j + i;
                Buffer.BlockCopy(outBlock, 0, a, 0, 8);
                for (int k = 0; k < 8; k++)
                {
                    a[7 - k] ^= (byte)(t >> (8 * k));
                }

                Buffer.BlockCopy(outBlock, 8, r, (i - 1) * 8, 8);
            }
        }

        byte[] result = new byte[data.Length + 8];
        Buffer.BlockCopy(a, 0, result, 0, 8);
        Buffer.BlockCopy(r, 0, result, 8, data.Length);
        return result;
    }

    /// <summary>AES-KW unwrap (RFC 3394 §2.2.2): an integrity failure is an <c>OperationError</c>.</summary>
    internal static byte[] AesKwUnwrap(byte[] key, byte[] wrapped)
    {
        if (wrapped.Length % 8 != 0 || wrapped.Length < 24)
        {
            throw OperationError("The wrapped key must be a multiple of 8 bytes and at least 24 bytes long.");
        }

        int n = wrapped.Length / 8 - 1;
        using Aes aes = NewAes(key);
        byte[] a = new byte[8];
        Buffer.BlockCopy(wrapped, 0, a, 0, 8);
        byte[] r = new byte[n * 8];
        Buffer.BlockCopy(wrapped, 8, r, 0, n * 8);
        byte[] block = new byte[16];
        byte[] outBlock = new byte[16];
        for (int j = 5; j >= 0; j--)
        {
            for (int i = n; i >= 1; i--)
            {
                long t = (long)n * j + i;
                for (int k = 0; k < 8; k++)
                {
                    a[7 - k] ^= (byte)(t >> (8 * k));
                }

                Buffer.BlockCopy(a, 0, block, 0, 8);
                Buffer.BlockCopy(r, (i - 1) * 8, block, 8, 8);
                aes.DecryptEcb(block, outBlock, PaddingMode.None);
                Buffer.BlockCopy(outBlock, 0, a, 0, 8);
                Buffer.BlockCopy(outBlock, 8, r, (i - 1) * 8, 8);
            }
        }

        if (!CryptographicOperations.FixedTimeEquals(a, KwIv))
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }

        return r;
    }

    // ---- RSA ------------------------------------------------------------------------------------------------------------------

    internal static RSA NewRsa(RSAParameters p)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportParameters(p);
            return rsa;
        }
        catch (CryptographicException)
        {
            rsa.Dispose();
            throw (DomException)WebErrors.Dom("The key data is not a valid RSA key.", "DataError");
        }
    }

    internal static byte[] RsaOaep(bool encrypt, RSAParameters key, string hash, byte[]? label, byte[] data)
    {
        if (label is { Length: > 0 })
        {
            throw NotSupported("RSA-OAEP labels are not supported on this platform.");
        }

        using RSA rsa = NewRsa(key);
        RSAEncryptionPadding padding = RSAEncryptionPadding.CreateOaep(HashName(hash));
        try
        {
            return encrypt ? rsa.Encrypt(data, padding) : rsa.Decrypt(data, padding);
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }
    }

    internal static byte[] RsaSign(RSAParameters key, string hash, bool pss, int saltLength, byte[] data)
    {
        if (pss && saltLength != HashBytes(hash))
        {
            throw NotSupported("RSA-PSS supports only a salt as long as the hash on this platform.");
        }

        using RSA rsa = NewRsa(key);
        try
        {
            return rsa.SignData(data, HashName(hash), pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }
    }

    internal static bool RsaVerify(RSAParameters key, string hash, bool pss, int saltLength, byte[] signature, byte[] data)
    {
        if (pss && saltLength != HashBytes(hash))
        {
            throw NotSupported("RSA-PSS supports only a salt as long as the hash on this platform.");
        }

        using RSA rsa = NewRsa(key);
        try
        {
            return rsa.VerifyData(data, signature, HashName(hash), pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // ---- elliptic curves ----------------------------------------------------------------------------------------------------

    internal static ECCurve Curve(string name) => name switch
    {
        "P-256" => ECCurve.NamedCurves.nistP256,
        "P-384" => ECCurve.NamedCurves.nistP384,
        "P-521" => ECCurve.NamedCurves.nistP521,
        _ => throw NotSupported("Unsupported named curve '" + name + "'."),
    };

    /// <summary>The curve's name for the OID of imported key parameters, or null when it is not one of the three.</summary>
    internal static string? CurveName(ECCurve curve) => curve.Oid?.Value switch
    {
        "1.2.840.10045.3.1.7" => "P-256",
        "1.3.132.0.34" => "P-384",
        "1.3.132.0.35" => "P-521",
        _ => curve.Oid?.FriendlyName switch
        {
            "nistP256" or "ECDSA_P256" => "P-256",
            "nistP384" or "ECDSA_P384" => "P-384",
            "nistP521" or "ECDSA_P521" => "P-521",
            _ => null,
        },
    };

    internal static int FieldBytes(string curve) => curve switch
    {
        "P-256" => 32,
        "P-384" => 48,
        _ => 66,
    };

    internal static byte[] EcdsaSign(ECParameters key, string hash, byte[] data)
    {
        using ECDsa ec = NewEcdsa(key);
        try
        {
            return ec.SignData(data, HashName(hash), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }
    }

    internal static bool EcdsaVerify(ECParameters key, string hash, byte[] signature, byte[] data)
    {
        using ECDsa ec = NewEcdsa(key);
        try
        {
            return ec.VerifyData(data, signature, HashName(hash), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static ECDsa NewEcdsa(ECParameters p)
    {
        var ec = ECDsa.Create();
        try
        {
            ec.ImportParameters(p);
            return ec;
        }
        catch (CryptographicException)
        {
            ec.Dispose();
            throw (DomException)WebErrors.Dom("The key data is not a valid elliptic curve key.", "DataError");
        }
    }

    internal static byte[] EcdhDerive(ECParameters privateKey, ECParameters publicKey, uint? lengthBits)
    {
        byte[] secret;
        try
        {
            using var priv = ECDiffieHellman.Create(privateKey);
            using var pub = ECDiffieHellman.Create(new ECParameters { Curve = publicKey.Curve, Q = publicKey.Q });
            secret = priv.DeriveRawSecretAgreement(pub.PublicKey);
        }
        catch (CryptographicException)
        {
            throw OperationError("The operation failed for an operation-specific reason");
        }

        return lengthBits is null ? secret : TakeBits(secret, lengthBits.Value);
    }

    /// <summary>The first <paramref name="bits"/> bits of <paramref name="data"/>; extra bits of the last byte are zeroed.</summary>
    internal static byte[] TakeBits(byte[] data, uint bits)
    {
        if ((ulong)bits > (ulong)data.Length * 8)
        {
            throw OperationError("The length provided for derivation is too large.");
        }

        int bytes = (int)((bits + 7) / 8);
        byte[] result = data.AsSpan(0, bytes).ToArray();
        if (bits % 8 != 0 && bytes > 0)
        {
            result[bytes - 1] &= (byte)(0xFF << (8 - (int)(bits % 8)));
        }

        return result;
    }

    // ---- key derivation -----------------------------------------------------------------------------------------------------

    internal static byte[] Pbkdf2(byte[] password, byte[] salt, uint iterations, string hash, uint lengthBits)
    {
        if (lengthBits == 0 || lengthBits % 8 != 0)
        {
            throw OperationError("The length must be a non-zero multiple of 8.");
        }

        if (iterations == 0 || iterations > int.MaxValue)
        {
            throw OperationError("The iteration count must be between 1 and " + int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".");
        }

        if (lengthBits / 8 > 1 << 20)
        {
            throw OperationError("The requested length is too large.");
        }

        return Rfc2898DeriveBytes.Pbkdf2(password, salt, (int)iterations, HashName(hash), (int)(lengthBits / 8));
    }

    internal static byte[] Hkdf(byte[] key, byte[] salt, byte[] info, string hash, uint lengthBits)
    {
        if (lengthBits % 8 != 0 || lengthBits / 8 > 255L * HashBytes(hash))
        {
            throw OperationError("The length must be a multiple of 8 and at most 255 times the hash length.");
        }

        return HKDF.DeriveKey(HashName(hash), key, (int)(lengthBits / 8), salt, info);
    }
}
