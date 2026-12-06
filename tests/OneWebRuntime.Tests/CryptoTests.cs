using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RecursiveAI.OneWebRuntime.Crypto;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Host;
using RecursiveAI.OneWebRuntime.Hosting;
using Xunit;

namespace RecursiveAI.OneWebRuntime.Tests;

/// <summary>
/// Web Crypto against published test vectors: FIPS 180-4 / RFC 3174 (SHA), RFC 2202 and RFC 4231 (HMAC), NIST SP 800-38A (AES-CBC, AES-CTR),
/// the GCM specification's test case 2, RFC 3394 (AES-KW), RFC 6070 (PBKDF2), RFC 5869 (HKDF) and RFC 6979 (ECDSA P-256). RSA and ECDH, which
/// have no deterministic vector for a freshly generated key, are checked by round trips and cross-format import.
/// </summary>
public sealed class CryptoTests
{
    private readonly ManualSynchronizationContext _sync = new();
    private readonly ScriptingContext _context;
    private readonly SubtleCrypto _subtle;

    public CryptoTests()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        _context = new ScriptingContext(new WebHost { Clock = clock, Scheduler = clock, SynchronizationContext = _sync }, new Uri("https://app.test/"));
        _subtle = _context.WindowObject.Crypto.Subtle;
    }

    private static Union<object, string> Alg(string name) => new(name);

    private static Union<object, string> Alg(object parameters) => new(parameters);

    private static byte[] H(string hex) => Convert.FromHexString(hex.Replace(" ", "", StringComparison.Ordinal));

    private static string X(Memory<byte> bytes) => Convert.ToHexStringLower(bytes.Span);

    private T Await<T>(Task<T> task)
    {
        _sync.RunUntilEmpty();
        Assert.True(task.IsCompleted, "the operation did not settle");
        return task.GetAwaiter().GetResult();
    }

    private string ErrorName<T>(Task<T> task)
    {
        _sync.RunUntilEmpty();
        Assert.True(task.IsFaulted, "expected a rejection");
        Exception e = task.Exception!.InnerException!;
        return e is DomException d ? d.Name : e.GetType().Name;
    }

    private static KeyUsage[] U(params KeyUsage[] usages) => usages;

    private CryptoKey Import(string hex, string algorithm, params KeyUsage[] usages) =>
        Await(_subtle.ImportKey(KeyFormat.Raw, H(hex), Alg(algorithm), true, usages));

    // ---- Crypto -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void GetRandomValues_fills_in_place_enforces_the_quota_and_rejects_other_objects()
    {
        Crypto.Crypto crypto = _context.WindowObject.Crypto;
        Assert.Same(crypto, _context.WindowObject.Crypto);
        Assert.Same(crypto.Subtle, crypto.Subtle);
        byte[] a = new byte[64];
        Assert.Same(a, crypto.GetRandomValues(a));
        Assert.Contains(a, b => b != 0);
        crypto.GetRandomValues(new byte[65536]);
        Assert.Equal("QuotaExceededError", Assert.Throws<DomException>(() => crypto.GetRandomValues(new byte[65537])).Name);
        Assert.Equal("TypeMismatchError", Assert.Throws<DomException>(() => crypto.GetRandomValues("text")).Name);
    }

    [Fact]
    public void RandomUUID_is_a_version_4_uuid()
    {
        string id = _context.WindowObject.Crypto.RandomUUID();
        Assert.Matches("^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$", id);
        Assert.NotEqual(id, _context.WindowObject.Crypto.RandomUUID());
    }

    [Fact]
    public void Operations_settle_in_a_later_loop_task_not_synchronously()
    {
        Task<Memory<byte>> t = _subtle.Digest(Alg("SHA-256"), Array.Empty<byte>());
        Assert.False(t.IsCompleted);
        _sync.RunUntilEmpty();
        Assert.True(t.IsCompletedSuccessfully);
    }

    // ---- digest and HMAC ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SHA-1", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    [InlineData("SHA-256", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("SHA-384", "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7")]
    [InlineData("SHA-512", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
    public void Digest_matches_the_FIPS_180_vectors_for_abc(string algorithm, string expected)
    {
        Assert.Equal(expected, X(Await(_subtle.Digest(Alg(algorithm.ToLowerInvariant()), "abc"u8.ToArray()))));
    }

    [Fact]
    public void Digest_rejects_unknown_algorithms_and_non_buffers()
    {
        Assert.Equal("NotSupportedError", ErrorName(_subtle.Digest(Alg("MD5"), new byte[1])));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.Digest(Alg("AES-GCM"), new byte[1])));
        Assert.Equal("ArgumentException", ErrorName(_subtle.Digest(Alg("SHA-256"), "text")));
    }

    [Fact]
    public void Hmac_matches_RFC_4231_and_RFC_2202_and_verifies()
    {
        string key = "0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b";
        CryptoKey k256 = Await(_subtle.ImportKey(KeyFormat.Raw, H(key), Alg(new HmacImportParams { Name = "HMAC", Hash = new Union<object, string>("SHA-256") }), false, U(KeyUsage.Sign, KeyUsage.Verify)));
        Memory<byte> mac = Await(_subtle.Sign(Alg("HMAC"), k256, "Hi There"u8.ToArray()));
        Assert.Equal("b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7", X(mac));
        Assert.True(Await(_subtle.Verify(Alg("HMAC"), k256, mac.ToArray(), "Hi There"u8.ToArray())));
        Assert.False(Await(_subtle.Verify(Alg("HMAC"), k256, mac.ToArray(), "Hi there"u8.ToArray())));

        CryptoKey k1 = Await(_subtle.ImportKey(KeyFormat.Raw, H(key), Alg(new HmacImportParams { Name = "HMAC", Hash = new Union<object, string>("SHA-1") }), false, U(KeyUsage.Sign)));
        Assert.Equal("b617318655057264e28bc0b6fb378c8ef146be00", X(Await(_subtle.Sign(Alg("HMAC"), k1, "Hi There"u8.ToArray()))));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Verify(Alg("HMAC"), k1, new byte[20], new byte[1])));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.Sign(Alg("AES-GCM"), k1, new byte[1])));
    }

    [Fact]
    public void Hmac_key_generation_defaults_to_the_block_size_and_round_trips_through_jwk()
    {
        CryptoKey k = ((Union<CryptoKey, CryptoKeyPair>)Await(_subtle.GenerateKey(Alg(new HmacKeyGenParams { Name = "HMAC", Hash = new Union<object, string>("SHA-512") }), true, U(KeyUsage.Sign, KeyUsage.Verify)))).As1();
        var algorithm = Assert.IsType<HmacKeyAlgorithm>(k.Algorithm);
        Assert.Equal((uint)1024, algorithm.Length);
        Assert.Equal("SHA-512", algorithm.Hash.Name);
        Assert.Equal(KeyType.Secret, k.Type);
        Assert.Equal(["sign", "verify"], ((IReadOnlyList<string>)k.Usages).ToArray());
        JsonWebKey jwk = Await(_subtle.ExportKey(KeyFormat.Jwk, k)).As2();
        Assert.Equal(("oct", "HS512", true), (jwk.Kty, jwk.Alg, jwk.Ext));
        CryptoKey again = Await(_subtle.ImportKey(KeyFormat.Jwk, jwk, Alg(new HmacImportParams { Name = "HMAC", Hash = new Union<object, string>("SHA-512") }), true, U(KeyUsage.Sign)));
        Assert.Equal(X(Await(_subtle.Sign(Alg("HMAC"), k, new byte[3]))), X(Await(_subtle.Sign(Alg("HMAC"), again, new byte[3]))));
    }

    // ---- AES ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AesCbc_matches_NIST_SP_800_38A_F_2_1_and_decrypts()
    {
        CryptoKey key = Import("2b7e151628aed2a6abf7158809cf4f3c", "AES-CBC", KeyUsage.Encrypt, KeyUsage.Decrypt);
        var p = new AesCbcParams { Name = "AES-CBC", Iv = H("000102030405060708090a0b0c0d0e0f") };
        byte[] plain = H("6bc1bee22e409f96e93d7e117393172a");
        byte[] cipher = Await(_subtle.Encrypt(Alg(p), key, plain)).ToArray();
        Assert.Equal(32, cipher.Length); // one block plus PKCS #7 padding
        Assert.Equal("7649abac8119b246cee98e9b12e9197d", Convert.ToHexStringLower(cipher.AsSpan(0, 16)));
        Assert.Equal(X(plain), X(Await(_subtle.Decrypt(Alg(p), key, cipher))));
        Assert.Equal("OperationError", ErrorName(_subtle.Encrypt(Alg(new AesCbcParams { Name = "AES-CBC", Iv = new byte[15] }), key, plain)));
    }

    [Fact]
    public void AesCtr_matches_NIST_SP_800_38A_F_5_1()
    {
        CryptoKey key = Import("2b7e151628aed2a6abf7158809cf4f3c", "AES-CTR", KeyUsage.Encrypt, KeyUsage.Decrypt);
        var p = new AesCtrParams { Name = "AES-CTR", Counter = H("f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff"), Length = 128 };
        byte[] plain = H("6bc1bee22e409f96e93d7e117393172a" + "ae2d8a571e03ac9c9eb76fac45af8e51");
        Memory<byte> cipher = Await(_subtle.Encrypt(Alg(p), key, plain));
        Assert.Equal("874d6191b620e3261bef6864990db6ce" + "9806f66b7970fdff8617187bb9fffdff", X(cipher));
        Assert.Equal(X(plain), X(Await(_subtle.Decrypt(Alg(p), key, cipher.ToArray()))));
    }

    [Fact]
    public void AesCtr_wraps_the_counter_inside_its_length_bits_only()
    {
        CryptoKey key = Import("2b7e151628aed2a6abf7158809cf4f3c", "AES-CTR", KeyUsage.Encrypt);
        // With an 8-bit counter, ff wraps to 00 without carrying into the byte before it.
        byte[] counter = H("00000000000000000000000000000000".Remove(30) + "ff");
        var p = new AesCtrParams { Name = "AES-CTR", Counter = counter, Length = 8 };
        byte[] two = Await(_subtle.Encrypt(Alg(p), key, new byte[32])).ToArray();
        byte[] first = Await(_subtle.Encrypt(Alg(new AesCtrParams { Name = "AES-CTR", Counter = H("00000000000000000000000000000000".Remove(30) + "ff"), Length = 128 }), key, new byte[16])).ToArray();
        byte[] wrapped = Await(_subtle.Encrypt(Alg(new AesCtrParams { Name = "AES-CTR", Counter = H("00000000000000000000000000000000"), Length = 8 }), key, new byte[16])).ToArray();
        Assert.Equal(Convert.ToHexStringLower(first), Convert.ToHexStringLower(two.AsSpan(0, 16)));
        Assert.Equal(Convert.ToHexStringLower(wrapped), Convert.ToHexStringLower(two.AsSpan(16, 16)));
        Assert.Equal("OperationError", ErrorName(_subtle.Encrypt(Alg(new AesCtrParams { Name = "AES-CTR", Counter = counter, Length = 1 }), key, new byte[48])));
    }

    [Fact]
    public void AesGcm_matches_the_GCM_specification_test_case_2_and_detects_tampering()
    {
        CryptoKey key = Import(new string('0', 32), "AES-GCM", KeyUsage.Encrypt, KeyUsage.Decrypt);
        var p = new AesGcmParams { Name = "AES-GCM", Iv = new byte[12] };
        Memory<byte> sealedData = Await(_subtle.Encrypt(Alg(p), key, new byte[16]));
        Assert.Equal("0388dace60b6a392f328c2b971b2fe78" + "ab6e47d42cec13bdf53a67b21257bddf", X(sealedData));
        Assert.Equal(new string('0', 32), X(Await(_subtle.Decrypt(Alg(p), key, sealedData.ToArray()))));
        byte[] bad = sealedData.ToArray();
        bad[0] ^= 1;
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg(p), key, bad)));
        Assert.Equal("OperationError", ErrorName(_subtle.Encrypt(Alg(new AesGcmParams { Name = "AES-GCM", Iv = Array.Empty<byte>() }), key, new byte[1])));
    }

    private const string GcmKey = "feffe9928665731c6d6a8f9467308308";
    private const string GcmPlain = "d9313225f88406e5a55909c5aff5269a86a7a9531534f7da2e4c303d8a318a721c3c0c95956809532fcf0e2449a6b525b16aedf5aa0de657ba637b39";
    private const string GcmAad = "feedfacedeadbeeffeedfacedeadbeefabaddad2";

    // The GCM specification's test cases 4 (96-bit iv), 5 (64-bit iv) and 6 (480-bit iv): the iv lengths other than 12 bytes, full tags.
    [Theory]
    [InlineData("cafebabefacedbaddecaf888", "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091", "5bc94fbc3221a5db94fae95ae7121a47")]
    [InlineData("cafebabefacedbad", "61353b4c2806934a777ff51fa22a4755699b2a714fcdc6f83766e5f97b6c742373806900e49f24b22b097544d4896b424989b5e1ebac0f07c23f4598", "3612d2e79e3b0785561be14aaca2fccb")]
    [InlineData("9313225df88406e555909c5aff5269aa6a7a9538534f7da1e4c303d2a318a728c3c0c95156809539fcf0e2429a6b525416aedbf5a0de6a57a637b39b", "8ce24998625615b603a033aca13fb894be9112a5c3a211a8ba262a3cca7e2ca701e4a9a4fba43c90ccdcb281d48c7c6fd62875d2aca417034c34aee5", "619cc5aefffe0bfa462af43c1699d050")]
    public void AesGcm_matches_the_GCM_specification_vectors_for_other_iv_lengths(string iv, string cipher, string tag)
    {
        CryptoKey key = Import(GcmKey, "AES-GCM", KeyUsage.Encrypt, KeyUsage.Decrypt);
        var p = new AesGcmParams { Name = "AES-GCM", Iv = H(iv), AdditionalData = H(GcmAad) };
        Assert.Equal(cipher + tag, X(Await(_subtle.Encrypt(Alg(p), key, H(GcmPlain)))));
        Assert.Equal(GcmPlain, X(Await(_subtle.Decrypt(Alg(p), key, H(cipher + tag)))));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(64)]
    [InlineData(96)]
    [InlineData(104)]
    [InlineData(112)]
    [InlineData(120)]
    [InlineData(128)]
    public void AesGcm_truncated_tags_are_the_leading_bytes_of_the_full_tag_and_are_checked(int tagBits)
    {
        // SP 800-38D 5.2.1.2: a tag of t bits is the leftmost t bits of the 128-bit tag.
        CryptoKey key = Import(GcmKey, "AES-GCM", KeyUsage.Encrypt, KeyUsage.Decrypt);
        byte[] iv = H("cafebabefacedbaddecaf888");
        string full = "42831ec2217774244b7221b784d0d49ce3aa212f2c02a4e035c17e2329aca12e21d514b25466931c7d8f6a5aac84aa051ba30b396a0aac973d58e091" + "5bc94fbc3221a5db94fae95ae7121a47";
        string expected = full[..(full.Length - 32 + tagBits / 4)];
        var p = new AesGcmParams { Name = "AES-GCM", Iv = iv, AdditionalData = H(GcmAad), TagLength = (byte)tagBits };
        byte[] sealedData = Await(_subtle.Encrypt(Alg(p), key, H(GcmPlain))).ToArray();
        Assert.Equal(expected, X(sealedData));
        Assert.Equal(GcmPlain, X(Await(_subtle.Decrypt(Alg(p), key, sealedData))));

        byte[] wrongTag = (byte[])sealedData.Clone();
        wrongTag[^1] ^= 0x80;
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg(p), key, wrongTag)));
        byte[] wrongText = (byte[])sealedData.Clone();
        wrongText[3] ^= 1;
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg(p), key, wrongText)));
        var otherAad = new AesGcmParams { Name = "AES-GCM", Iv = iv, AdditionalData = new byte[] { 9 }, TagLength = (byte)tagBits };
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg(otherAad), key, sealedData)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(1000)]
    public void The_managed_GCM_agrees_with_the_platform_GCM_on_every_tag_length(int length)
    {
        byte[] key = H(GcmKey), iv = new byte[12], aad = [1, 2, 3, 4, 5], data = new byte[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 7);
        }

        if (!System.Security.Cryptography.AesGcm.IsSupported)
        {
            return;
        }

        var reference = new byte[length + 16];
        using (var gcm = new System.Security.Cryptography.AesGcm(key, 16))
        {
            gcm.Encrypt(iv, data, reference.AsSpan(0, length), reference.AsSpan(length, 16), aad);
        }

        foreach (int tagBytes in new[] { 4, 8, 12, 13, 14, 15, 16 })
        {
            byte[] mine = GaloisCounterMode.Encrypt(key, iv, aad, tagBytes, data);
            Assert.Equal(Convert.ToHexString(reference.AsSpan(0, length + tagBytes)), Convert.ToHexString(mine));
            Assert.Equal(Convert.ToHexString(data), Convert.ToHexString(GaloisCounterMode.Decrypt(key, iv, aad, tagBytes, mine)));
        }
    }

    [Fact]
    public void AesGcm_authenticates_additional_data()
    {
        CryptoKey key = Import(new string('1', 32), "AES-GCM", KeyUsage.Encrypt, KeyUsage.Decrypt);
        var with = new AesGcmParams { Name = "AES-GCM", Iv = new byte[12], AdditionalData = new byte[] { 1, 2, 3 }, TagLength = 96 };
        byte[] c = Await(_subtle.Encrypt(Alg(with), key, new byte[5])).ToArray();
        Assert.Equal(5 + 12, c.Length);
        Assert.Equal(5, Await(_subtle.Decrypt(Alg(with), key, c)).Length);
        var without = new AesGcmParams { Name = "AES-GCM", Iv = new byte[12], TagLength = 96 };
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg(without), key, c)));
    }

    [Fact]
    public void Keys_check_algorithm_usage_length_and_extractability()
    {
        CryptoKey key = Import("000102030405060708090a0b0c0d0e0f", "AES-CBC", KeyUsage.Encrypt);
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Decrypt(Alg(new AesCbcParams { Name = "AES-CBC", Iv = new byte[16] }), key, new byte[16])));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Encrypt(Alg(new AesGcmParams { Name = "AES-GCM", Iv = new byte[12] }), key, new byte[16])));
        Assert.Equal("DataError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, new byte[15], Alg("AES-CBC"), true, U(KeyUsage.Encrypt))));
        Assert.Equal("SyntaxError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, new byte[16], Alg("AES-CBC"), true, U())));
        Assert.Equal("SyntaxError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, new byte[16], Alg("AES-CBC"), true, U(KeyUsage.Sign))));
        Assert.Equal("OperationError", ErrorName(_subtle.GenerateKey(Alg(new AesKeyGenParams { Name = "AES-CBC", Length = 100 }), true, U(KeyUsage.Encrypt))));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, new byte[32], Alg("Ed25519"), true, U(KeyUsage.Sign))));
        CryptoKey locked = Await(_subtle.ImportKey(KeyFormat.Raw, new byte[16], Alg("AES-CBC"), false, U(KeyUsage.Encrypt)));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.ExportKey(KeyFormat.Raw, locked)));
        Assert.False(locked.Extractable);
        Assert.Equal(16u * 8, ((AesKeyAlgorithm)locked.Algorithm).Length);
        Assert.Same(locked.Usages, locked.Usages);
    }

    [Fact]
    public void AesKw_matches_RFC_3394_section_4_1_and_wraps_keys_in_every_format()
    {
        CryptoKey kek = Import("000102030405060708090a0b0c0d0e0f", "AES-KW", KeyUsage.WrapKey, KeyUsage.UnwrapKey);
        CryptoKey target = Import("00112233445566778899aabbccddeeff", "AES-GCM", KeyUsage.Encrypt);
        Memory<byte> wrapped = Await(_subtle.WrapKey(KeyFormat.Raw, target, kek, Alg("AES-KW")));
        Assert.Equal("1fa68b0a8112b447aef34bd8fb5a7b829d3e862371d2cfe5", X(wrapped));
        CryptoKey back = Await(_subtle.UnwrapKey(KeyFormat.Raw, wrapped.ToArray(), kek, Alg("AES-KW"), Alg("AES-GCM"), true, U(KeyUsage.Encrypt)));
        Assert.Equal("00112233445566778899aabbccddeeff", X(Await(_subtle.ExportKey(KeyFormat.Raw, back)).As1()));

        // A JSON Web Key wrapped by AES-KW needs its length padded to 8 bytes by the caller; AES-CBC wraps any length.
        CryptoKey cbc = Import("2b7e151628aed2a6abf7158809cf4f3c", "AES-CBC", KeyUsage.WrapKey, KeyUsage.UnwrapKey);
        var iv = new AesCbcParams { Name = "AES-CBC", Iv = new byte[16] };
        Memory<byte> jwkWrapped = Await(_subtle.WrapKey(KeyFormat.Jwk, target, cbc, Alg(iv)));
        CryptoKey fromJwk = Await(_subtle.UnwrapKey(KeyFormat.Jwk, jwkWrapped.ToArray(), cbc, Alg(iv), Alg("AES-GCM"), true, U(KeyUsage.Encrypt)));
        Assert.Equal("00112233445566778899aabbccddeeff", X(Await(_subtle.ExportKey(KeyFormat.Raw, fromJwk)).As1()));

        byte[] tampered = wrapped.ToArray();
        tampered[3] ^= 1;
        Assert.Equal("OperationError", ErrorName(_subtle.UnwrapKey(KeyFormat.Raw, tampered, kek, Alg("AES-KW"), Alg("AES-GCM"), true, U(KeyUsage.Encrypt))));
    }

    // ---- key derivation ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Pbkdf2_matches_RFC_6070()
    {
        CryptoKey password = Await(_subtle.ImportKey(KeyFormat.Raw, "password"u8.ToArray(), Alg("PBKDF2"), false, U(KeyUsage.DeriveBits, KeyUsage.DeriveKey)));
        Union<object, string> One(uint iterations) => Alg(new Pbkdf2Params { Name = "PBKDF2", Hash = new Union<object, string>("SHA-1"), Salt = "salt"u8.ToArray(), Iterations = iterations });
        Assert.Equal("0c60c80f961f0e71f3a9b524af6012062fe037a6", X(Await(_subtle.DeriveBits(One(1), password, 160))));
        Assert.Equal("ea6c014dc72d6f8ccd1ed92ace1d41f0d8de8957", X(Await(_subtle.DeriveBits(One(2), password, 160))));
        Assert.Equal("OperationError", ErrorName(_subtle.DeriveBits(One(0), password, 160)));
        Assert.Equal("OperationError", ErrorName(_subtle.DeriveBits(One(1), password, 7)));
        Assert.Equal("SyntaxError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, new byte[1], Alg("PBKDF2"), true, U(KeyUsage.DeriveBits))));
    }

    [Fact]
    public void Hkdf_matches_RFC_5869_test_case_1_and_deriveKey_makes_a_working_AES_key()
    {
        CryptoKey ikm = Await(_subtle.ImportKey(KeyFormat.Raw, H("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), Alg("HKDF"), false, U(KeyUsage.DeriveBits, KeyUsage.DeriveKey)));
        var p = new HkdfParams
        {
            Name = "HKDF",
            Hash = new Union<object, string>("SHA-256"),
            Salt = H("000102030405060708090a0b0c"),
            Info = H("f0f1f2f3f4f5f6f7f8f9"),
        };
        Assert.Equal("3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865", X(Await(_subtle.DeriveBits(Alg(p), ikm, 42 * 8))));

        CryptoKey aes = Await(_subtle.DeriveKey(Alg(p), ikm, Alg(new AesKeyGenParams { Name = "AES-GCM", Length = 128 }), true, U(KeyUsage.Encrypt, KeyUsage.Decrypt)));
        Assert.Equal("3cb25f25faacd57a90434f64d0362f2a", X(Await(_subtle.ExportKey(KeyFormat.Raw, aes)).As1()));
        Assert.Equal("OperationError", ErrorName(_subtle.DeriveBits(Alg(p), ikm, 255 * 32 * 8 + 8)));
    }

    // ---- elliptic curves --------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ecdsa_verifies_the_RFC_6979_A_2_5_signature_and_rejects_changes()
    {
        const string ux = "60FED4BA255A9D31C961EB74C6356D68C049B8923B61FA6CE669622E60F29FB6";
        const string uy = "7903FE1008B8BC99A41AE9E95628BC64F2F1B20C2D7E9F5177A3C294D4462299";
        CryptoKey pub = Await(_subtle.ImportKey(KeyFormat.Raw, H("04" + ux + uy), Alg(new EcKeyImportParams { Name = "ECDSA", NamedCurve = "P-256" }), true, U(KeyUsage.Verify)));
        byte[] signature = H("EFD48B2AACB6A8FD1140DD9CD45E81D69D2C877B56AAF991C34D0EA84EAF3716" + "F7CB1C942D657C41D436C7A1B6E29F65F3E900DBB9AFF4064DC4AB2F843ACDA8");
        var verify = new EcdsaParams { Name = "ECDSA", Hash = new Union<object, string>("SHA-256") };
        Assert.True(Await(_subtle.Verify(Alg(verify), pub, signature, "sample"u8.ToArray())));
        Assert.False(Await(_subtle.Verify(Alg(verify), pub, signature, "Sample"u8.ToArray())));
        signature[5] ^= 1;
        Assert.False(Await(_subtle.Verify(Alg(verify), pub, signature, "sample"u8.ToArray())));
        Assert.False(Await(_subtle.Verify(Alg(verify), pub, new byte[10], "sample"u8.ToArray())));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Sign(Alg(verify), pub, new byte[1])));
    }

    [Theory]
    [InlineData("P-256", 64)]
    [InlineData("P-384", 96)]
    [InlineData("P-521", 132)]
    public void Ecdsa_sign_verify_and_every_key_format_round_trips(string curve, int signatureBytes)
    {
        var gen = new EcKeyGenParams { Name = "ECDSA", NamedCurve = curve };
        CryptoKeyPair pair = Await(_subtle.GenerateKey(Alg(gen), true, U(KeyUsage.Sign, KeyUsage.Verify))).As2();
        Assert.Equal(KeyType.Public, pair.PublicKey!.Type);
        Assert.Equal(KeyType.Private, pair.PrivateKey!.Type);
        Assert.Equal(["verify"], ((IReadOnlyList<string>)pair.PublicKey.Usages).ToArray());
        Assert.Equal(["sign"], ((IReadOnlyList<string>)pair.PrivateKey.Usages).ToArray());
        Assert.Equal(curve, ((EcKeyAlgorithm)pair.PublicKey.Algorithm).NamedCurve);
        var sign = new EcdsaParams { Name = "ECDSA", Hash = new Union<object, string>("SHA-384") };
        byte[] sig = Await(_subtle.Sign(Alg(sign), pair.PrivateKey, "msg"u8.ToArray())).ToArray();
        Assert.Equal(signatureBytes, sig.Length);
        Assert.True(Await(_subtle.Verify(Alg(sign), pair.PublicKey, sig, "msg"u8.ToArray())));

        var import = new EcKeyImportParams { Name = "ECDSA", NamedCurve = curve };
        byte[] raw = Await(_subtle.ExportKey(KeyFormat.Raw, pair.PublicKey)).As1().ToArray();
        byte[] spki = Await(_subtle.ExportKey(KeyFormat.Spki, pair.PublicKey)).As1().ToArray();
        byte[] pkcs8 = Await(_subtle.ExportKey(KeyFormat.Pkcs8, pair.PrivateKey)).As1().ToArray();
        JsonWebKey jwkPublic = Await(_subtle.ExportKey(KeyFormat.Jwk, pair.PublicKey)).As2();
        JsonWebKey jwkPrivate = Await(_subtle.ExportKey(KeyFormat.Jwk, pair.PrivateKey)).As2();
        Assert.Equal(("EC", curve), (jwkPublic.Kty, jwkPublic.Crv));
        Assert.Null(jwkPublic.D);
        Assert.NotNull(jwkPrivate.D);
        Assert.Equal(1 + 2 * (signatureBytes / 2), raw.Length);

        foreach (CryptoKey imported in new[]
        {
            Await(_subtle.ImportKey(KeyFormat.Raw, raw, Alg(import), true, U(KeyUsage.Verify))),
            Await(_subtle.ImportKey(KeyFormat.Spki, spki, Alg(import), true, U(KeyUsage.Verify))),
            Await(_subtle.ImportKey(KeyFormat.Jwk, jwkPublic, Alg(import), true, U(KeyUsage.Verify))),
        })
        {
            Assert.True(Await(_subtle.Verify(Alg(sign), imported, sig, "msg"u8.ToArray())));
        }

        foreach (CryptoKey imported in new[]
        {
            Await(_subtle.ImportKey(KeyFormat.Pkcs8, pkcs8, Alg(import), true, U(KeyUsage.Sign))),
            Await(_subtle.ImportKey(KeyFormat.Jwk, jwkPrivate, Alg(import), true, U(KeyUsage.Sign))),
        })
        {
            Assert.True(Await(_subtle.Verify(Alg(sign), pair.PublicKey, Await(_subtle.Sign(Alg(sign), imported, "again"u8.ToArray())).ToArray(), "again"u8.ToArray())));
        }

        Assert.Equal("InvalidAccessError", ErrorName(_subtle.ExportKey(KeyFormat.Raw, pair.PrivateKey)));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.ExportKey(KeyFormat.Spki, pair.PrivateKey)));
        Assert.Equal("DataError", ErrorName(_subtle.ImportKey(KeyFormat.Raw, raw, Alg(new EcKeyImportParams { Name = "ECDSA", NamedCurve = curve == "P-256" ? "P-384" : "P-256" }), true, U(KeyUsage.Verify))));
    }

    [Fact]
    public void Ecdh_agrees_from_both_sides_and_truncates_to_the_requested_bits()
    {
        var gen = new EcKeyGenParams { Name = "ECDH", NamedCurve = "P-256" };
        CryptoKeyPair a = Await(_subtle.GenerateKey(Alg(gen), false, U(KeyUsage.DeriveBits, KeyUsage.DeriveKey))).As2();
        CryptoKeyPair b = Await(_subtle.GenerateKey(Alg(gen), false, U(KeyUsage.DeriveBits))).As2();
        Assert.Empty((IReadOnlyList<string>)a.PublicKey!.Usages);
        Memory<byte> ab = Await(_subtle.DeriveBits(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = b.PublicKey! }), a.PrivateKey!, 256));
        Memory<byte> ba = Await(_subtle.DeriveBits(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = a.PublicKey }), b.PrivateKey!, null));
        Assert.Equal(32, ab.Length);
        Assert.Equal(X(ab), X(ba));
        Assert.Equal(X(ab).Substring(0, 4), X(Await(_subtle.DeriveBits(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = b.PublicKey! }), a.PrivateKey!, 16))));
        Assert.Equal("OperationError", ErrorName(_subtle.DeriveBits(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = b.PublicKey! }), a.PrivateKey!, 264)));
        CryptoKey aes = Await(_subtle.DeriveKey(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = b.PublicKey! }), a.PrivateKey!, Alg(new AesKeyGenParams { Name = "AES-GCM", Length = 256 }), true, U(KeyUsage.Encrypt)));
        Assert.Equal(X(ab), X(Await(_subtle.ExportKey(KeyFormat.Raw, aes)).As1()));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.DeriveBits(Alg(new EcdhKeyDeriveParams { Name = "ECDH", Public = a.PrivateKey! }), a.PrivateKey!, 8)));
    }

    // ---- RSA --------------------------------------------------------------------------------------------------------------------

    private static readonly byte[] Exponent65537 = [1, 0, 1];

    private CryptoKeyPair Rsa(string name, string hash, params KeyUsage[] usages) =>
        Await(_subtle.GenerateKey(Alg(new RsaHashedKeyGenParams { Name = name, ModulusLength = 2048, PublicExponent = Exponent65537, Hash = new Union<object, string>(hash) }), true, usages)).As2();

    [Fact]
    public void RsaSsaPkcs1_signs_verifies_and_survives_export_and_import()
    {
        CryptoKeyPair pair = Rsa("RSASSA-PKCS1-v1_5", "SHA-256", KeyUsage.Sign, KeyUsage.Verify);
        var algorithm = Assert.IsType<RsaHashedKeyAlgorithm>(pair.PublicKey!.Algorithm);
        Assert.Equal((2048u, "SHA-256"), (algorithm.ModulusLength, algorithm.Hash.Name));
        Assert.Equal("010001", X(algorithm.PublicExponent));
        byte[] sig = Await(_subtle.Sign(Alg("RSASSA-PKCS1-v1_5"), pair.PrivateKey!, "payload"u8.ToArray())).ToArray();
        Assert.Equal(256, sig.Length);
        Assert.True(Await(_subtle.Verify(Alg("RSASSA-PKCS1-v1_5"), pair.PublicKey, sig, "payload"u8.ToArray())));
        Assert.False(Await(_subtle.Verify(Alg("RSASSA-PKCS1-v1_5"), pair.PublicKey, sig, "payloaD"u8.ToArray())));

        var import = new RsaHashedImportParams { Name = "RSASSA-PKCS1-v1_5", Hash = new Union<object, string>("SHA-256") };
        CryptoKey fromSpki = Await(_subtle.ImportKey(KeyFormat.Spki, Await(_subtle.ExportKey(KeyFormat.Spki, pair.PublicKey)).As1().ToArray(), Alg(import), true, U(KeyUsage.Verify)));
        Assert.True(Await(_subtle.Verify(Alg("RSASSA-PKCS1-v1_5"), fromSpki, sig, "payload"u8.ToArray())));
        JsonWebKey jwk = Await(_subtle.ExportKey(KeyFormat.Jwk, pair.PrivateKey!)).As2();
        Assert.Equal(("RSA", "RS256"), (jwk.Kty, jwk.Alg));
        Assert.Equal("AQAB", jwk.E);
        CryptoKey fromJwk = Await(_subtle.ImportKey(KeyFormat.Jwk, jwk, Alg(import), true, U(KeyUsage.Sign)));
        Assert.Equal(X(sig), X(Await(_subtle.Sign(Alg("RSASSA-PKCS1-v1_5"), fromJwk, "payload"u8.ToArray())))); // PKCS #1 v1.5 signatures are deterministic
        CryptoKey fromPkcs8 = Await(_subtle.ImportKey(KeyFormat.Pkcs8, Await(_subtle.ExportKey(KeyFormat.Pkcs8, pair.PrivateKey!)).As1().ToArray(), Alg(import), true, U(KeyUsage.Sign)));
        Assert.Equal(X(sig), X(Await(_subtle.Sign(Alg("RSASSA-PKCS1-v1_5"), fromPkcs8, "payload"u8.ToArray()))));

        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Sign(Alg("RSASSA-PKCS1-v1_5"), pair.PublicKey, new byte[1])));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Sign(Alg(new RsaPssParams { Name = "RSA-PSS", SaltLength = 32 }), pair.PrivateKey!, new byte[1])));
    }

    [Fact]
    public void RsaPss_with_a_hash_length_salt_signs_and_verifies()
    {
        CryptoKeyPair pair = Rsa("RSA-PSS", "SHA-256", KeyUsage.Sign, KeyUsage.Verify);
        var p = new RsaPssParams { Name = "RSA-PSS", SaltLength = 32 };
        byte[] sig = Await(_subtle.Sign(Alg(p), pair.PrivateKey!, "m"u8.ToArray())).ToArray();
        Assert.True(Await(_subtle.Verify(Alg(p), pair.PublicKey!, sig, "m"u8.ToArray())));
        Assert.False(Await(_subtle.Verify(Alg(p), pair.PublicKey!, sig, "n"u8.ToArray())));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.Sign(Alg(new RsaPssParams { Name = "RSA-PSS", SaltLength = 10 }), pair.PrivateKey!, new byte[1])));
        Assert.Equal("PS256", Await(_subtle.ExportKey(KeyFormat.Jwk, pair.PublicKey!)).As2().Alg);
    }

    [Fact]
    public void RsaOaep_encrypts_decrypts_and_wraps_a_key()
    {
        CryptoKeyPair pair = Rsa("RSA-OAEP", "SHA-256", KeyUsage.Encrypt, KeyUsage.Decrypt, KeyUsage.WrapKey, KeyUsage.UnwrapKey);
        Assert.Equal(["encrypt", "wrapKey"], ((IReadOnlyList<string>)pair.PublicKey!.Usages).ToArray());
        Assert.Equal(["decrypt", "unwrapKey"], ((IReadOnlyList<string>)pair.PrivateKey!.Usages).ToArray());
        byte[] c = Await(_subtle.Encrypt(Alg("RSA-OAEP"), pair.PublicKey, "secret"u8.ToArray())).ToArray();
        Assert.Equal("secret", System.Text.Encoding.UTF8.GetString(Await(_subtle.Decrypt(Alg("RSA-OAEP"), pair.PrivateKey, c)).Span));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.Encrypt(Alg(new RsaOaepParams { Name = "RSA-OAEP", Label = new byte[] { 1 } }), pair.PublicKey, new byte[1])));
        Assert.Equal("InvalidAccessError", ErrorName(_subtle.Encrypt(Alg("RSA-OAEP"), pair.PrivateKey, new byte[1])));
        c[10] ^= 1;
        Assert.Equal("OperationError", ErrorName(_subtle.Decrypt(Alg("RSA-OAEP"), pair.PrivateKey, c)));

        CryptoKey aes = Import("2b7e151628aed2a6abf7158809cf4f3c", "AES-GCM", KeyUsage.Encrypt);
        Memory<byte> wrapped = Await(_subtle.WrapKey(KeyFormat.Raw, aes, pair.PublicKey, Alg("RSA-OAEP")));
        CryptoKey back = Await(_subtle.UnwrapKey(KeyFormat.Raw, wrapped.ToArray(), pair.PrivateKey, Alg("RSA-OAEP"), Alg("AES-GCM"), true, U(KeyUsage.Decrypt)));
        Assert.Equal("2b7e151628aed2a6abf7158809cf4f3c", X(Await(_subtle.ExportKey(KeyFormat.Raw, back)).As1()));
    }

    [Fact]
    public void RSA_generation_checks_usages_exponent_and_size()
    {
        Union<object, string> Gen(uint bits, byte[] e) => Alg(new RsaHashedKeyGenParams { Name = "RSA-PSS", ModulusLength = bits, PublicExponent = e, Hash = new Union<object, string>("SHA-256") });
        Assert.Equal("SyntaxError", ErrorName(_subtle.GenerateKey(Gen(2048, Exponent65537), true, U(KeyUsage.Encrypt))));
        Assert.Equal("SyntaxError", ErrorName(_subtle.GenerateKey(Gen(2048, Exponent65537), true, U(KeyUsage.Verify))));
        Assert.Equal("NotSupportedError", ErrorName(_subtle.GenerateKey(Gen(2048, [3]), true, U(KeyUsage.Sign))));
        Assert.Equal("OperationError", ErrorName(_subtle.GenerateKey(Gen(100, Exponent65537), true, U(KeyUsage.Sign))));
    }

    // ---- Web IDL surface --------------------------------------------------------------------------------------------------------

    [Fact]
    public void String_keyed_parameter_bags_work_like_typed_dictionaries()
    {
        var bag = new Dictionary<string, object?> { ["name"] = "AES-GCM", ["iv"] = new byte[12], ["tagLength"] = 128u };
        CryptoKey key = Import(new string('0', 32), "AES-GCM", KeyUsage.Encrypt);
        Assert.Equal("0388dace60b6a392f328c2b971b2fe78" + "ab6e47d42cec13bdf53a67b21257bddf", X(Await(_subtle.Encrypt(new Union<object, string>(bag), key, new byte[16]))));
        Assert.Equal("ArgumentException", ErrorName(_subtle.Encrypt(new Union<object, string>(new Dictionary<string, object?> { ["iv"] = new byte[12] }), key, new byte[16])));
    }
}
