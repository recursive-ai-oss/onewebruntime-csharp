using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using RecursiveAI.OneWebRuntime.Dom;
using RecursiveAI.OneWebRuntime.Hosting;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>
/// <c>Crypto</c> (Web Cryptography API §10): random values, UUIDs and <see cref="SubtleCrypto"/>. Window documents are secure contexts here,
/// so <see cref="Subtle"/> is always present.
/// </summary>
/// <remarks>Threading: event-loop thread only. Random bytes come from the operating system through <see cref="RandomNumberGenerator"/>.</remarks>
public partial class Crypto
{
    /// <summary>The most bytes one <see cref="GetRandomValues"/> call fills (Web Cryptography API §10.1.1).</summary>
    public const int MaxRandomBytes = 65536;

    private readonly ScriptingContext? _context;
    private SubtleCrypto? _subtle;

    internal Crypto(ScriptingContext context)
        : this()
    {
        _context = context;
    }

    /// <summary><c>crypto.subtle</c>: the same object on every read.</summary>
    public virtual partial SubtleCrypto Subtle => _subtle ??= new SubtleCrypto(_context ?? throw new InvalidOperationException("This Crypto has no document."));

    /// <summary>
    /// <c>crypto.getRandomValues(array)</c> (§10.1.1): fills <paramref name="array"/> with cryptographically strong random bytes and returns it.
    /// </summary>
    /// <param name="array">A <c>byte[]</c>, or a <see cref="Memory{T}"/> of byte, or a typed-array view of an integer element type. Bindings reject floating-point views before the call, since a view here does not know its element type.</param>
    /// <returns>The same object.</returns>
    /// <exception cref="DomException"><c>QuotaExceededError</c> when more than <see cref="MaxRandomBytes"/> bytes are asked for; <c>TypeMismatchError</c> for any other kind of object.</exception>
    public virtual partial object GetRandomValues(object array)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (array is Streams.ByteView { IsIntegerTypedArray: false })
        {
            throw WebErrors.Dom("The data argument must be an integer-type typed array.", "TypeMismatchError");
        }

        ArraySegment<byte> bytes = BufferBytes.Segment(array, forWrite: true)
            ?? throw WebErrors.Dom("The data argument must be an integer-type typed array.", "TypeMismatchError");
        if (bytes.Count > MaxRandomBytes)
        {
            throw WebErrors.Dom("The ArrayBufferView's byte length (" + bytes.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ") exceeds the number of bytes of entropy available via this API (65536).", "QuotaExceededError");
        }

        RandomNumberGenerator.Fill(bytes.AsSpan());
        return array;
    }

    /// <summary><c>crypto.randomUUID()</c> (§10.1.2): a random version 4 UUID in lower-case canonical form.</summary>
    public virtual partial string RandomUUID() => Guid.NewGuid().ToString("D");
}

/// <summary><c>CryptoKey</c> (Web Cryptography API §13): an opaque key with its algorithm, usages and extractability.</summary>
/// <remarks>Immutable once made. Structured cloning of keys is not implemented.</remarks>
public partial class CryptoKey
{
    private KeyType _type;
    private bool _extractable;
    private KeyAlgorithm _algorithm = null!;
    private IReadOnlyList<string> _usages = [];

    internal KeyMaterial Material { get; private set; } = null!;

    /// <summary>The registered algorithm name this key was made for (<c>AES-GCM</c>, <c>RSA-PSS</c>, …).</summary>
    internal string AlgorithmName => _algorithm.Name;

    internal static CryptoKey Make(KeyType type, bool extractable, KeyAlgorithm algorithm, IEnumerable<string> usages, KeyMaterial material) =>
        new()
        {
            _type = type,
            _extractable = extractable,
            _algorithm = algorithm,
            _usages = KeyUsages.Order(usages),
            Material = material,
        };

    /// <summary><c>key.type</c>: <c>public</c>, <c>private</c> or <c>secret</c>.</summary>
    public virtual partial KeyType Type => _type;

    /// <summary><c>key.extractable</c>: whether <c>exportKey</c> and <c>wrapKey</c> may reveal the key.</summary>
    public virtual partial bool Extractable => _extractable;

    /// <summary><c>key.algorithm</c>: the key's algorithm description, a <see cref="KeyAlgorithm"/> or one of its subclasses (<see cref="AesKeyAlgorithm"/>, <see cref="HmacKeyAlgorithm"/>, <see cref="RsaHashedKeyAlgorithm"/>, <see cref="EcKeyAlgorithm"/>).</summary>
    public virtual partial object Algorithm => _algorithm;

    /// <summary><c>key.usages</c>: an <see cref="IReadOnlyList{T}"/> of usage strings in the canonical order, the same list on every read.</summary>
    public virtual partial object Usages => _usages;

    internal IReadOnlyList<string> UsageList => _usages;

    internal bool HasUsage(string usage)
    {
        foreach (string u in _usages)
        {
            if (u == usage)
            {
                return true;
            }
        }

        return false;
    }

    internal KeyAlgorithm KeyAlgorithmInfo => _algorithm;
}

/// <summary>The secret or key-pair parameters a <see cref="CryptoKey"/> holds. Exactly one member is set.</summary>
internal sealed class KeyMaterial
{
    internal byte[]? Secret { get; init; }

    internal RSAParameters? Rsa { get; init; }

    internal ECParameters? Ec { get; init; }
}

/// <summary>The usage strings of §13 and their canonical order.</summary>
internal static class KeyUsages
{
    internal static readonly string[] All = ["encrypt", "decrypt", "sign", "verify", "deriveKey", "deriveBits", "wrapKey", "unwrapKey"];

    internal static IReadOnlyList<string> Order(IEnumerable<string> usages)
    {
        var set = new HashSet<string>(usages, StringComparer.Ordinal);
        var list = new List<string>(set.Count);
        foreach (string u in All)
        {
            if (set.Contains(u))
            {
                list.Add(u);
            }
        }

        return list;
    }
}

/// <summary>Reading a BufferSource argument: the bytes of a byte array, memory, segment or typed-array view.</summary>
internal static class BufferBytes
{
    /// <summary>The bytes <paramref name="value"/> exposes, or null when it is not a buffer source. A write through the segment reaches the original unless it came from a read-only memory.</summary>
    internal static ArraySegment<byte>? Segment(object value, bool forWrite)
    {
        switch (value)
        {
            case byte[] b:
                return new ArraySegment<byte>(b);
            case ArraySegment<byte> s:
                return s;
            case Memory<byte> m when System.Runtime.InteropServices.MemoryMarshal.TryGetArray((ReadOnlyMemory<byte>)m, out ArraySegment<byte> seg):
                return seg;
            case ReadOnlyMemory<byte> rom when !forWrite && System.Runtime.InteropServices.MemoryMarshal.TryGetArray(rom, out ArraySegment<byte> seg2):
                return seg2;
            case Streams.ByteView v:
                return new ArraySegment<byte>(v.Buffer, v.ByteOffset, v.ByteLength);
            default:
                return null;
        }
    }

    /// <summary>A copy of the bytes (Web IDL "get a copy of the bytes held by the buffer source").</summary>
    internal static byte[] Copy(object value, string what)
    {
        ArraySegment<byte> seg = Segment(value, forWrite: false)
            ?? throw WebErrors.TypeError("Failed to execute: " + what + " is not of type '(ArrayBuffer or ArrayBufferView)'.");
        return seg.AsSpan().ToArray();
    }
}
