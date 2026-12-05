using System;
using System.Collections.Generic;
using System.IO;

namespace RecursiveAI.OneWebRuntime.IndexedDb.Engine;

/// <summary>The type of a key (IndexedDB §2.4), in ascending order of the comparison between types.</summary>
internal enum KeyType : byte
{
    /// <summary>A number (a non-NaN double).</summary>
    Number = 1,
    /// <summary>A date (milliseconds since the epoch, not NaN).</summary>
    Date = 2,
    /// <summary>A string, compared by UTF-16 code units.</summary>
    String = 3,
    /// <summary>A byte sequence.</summary>
    Binary = 4,
    /// <summary>A list of keys.</summary>
    Array = 5,
}

/// <summary>
/// A key (IndexedDB §2.4): a number, date, string, binary or array key. Immutable. <see cref="Compare"/> is the specification's
/// "compare two keys": by type first (array above binary above string above date above number), then by value; strings by UTF-16 code
/// unit, binary byte by byte, arrays element by element and then by length.
/// </summary>
/// <remarks>Threading: immutable, any thread. Arrays hold their items by reference; callers never modify <see cref="Bytes"/> or <see cref="Items"/>.</remarks>
internal sealed class Key : IComparable<Key>, IEquatable<Key>
{
    /// <summary>The deepest array nesting <see cref="Decode"/> accepts.</summary>
    public const int MaxDepth = 256;

    private Key(KeyType type, double number, string? text, byte[]? bytes, Key[]? items)
    {
        Type = type;
        Number = number;
        Text = text;
        Bytes = bytes;
        Items = items;
    }

    /// <summary>The key's type.</summary>
    public KeyType Type { get; }

    /// <summary>The value of a number or date key.</summary>
    public double Number { get; }

    /// <summary>The value of a string key.</summary>
    public string? Text { get; }

    /// <summary>The value of a binary key. Do not modify.</summary>
    public byte[]? Bytes { get; }

    /// <summary>The members of an array key. Do not modify.</summary>
    public Key[]? Items { get; }

    /// <summary>A number key. NaN is not a key; the caller checks.</summary>
    public static Key FromNumber(double value) => new(KeyType.Number, value, null, null, null);

    /// <summary>A date key from a time value in milliseconds.</summary>
    public static Key FromDate(double milliseconds) => new(KeyType.Date, milliseconds, null, null, null);

    /// <summary>A string key.</summary>
    public static Key FromString(string value) => new(KeyType.String, 0, value ?? throw new ArgumentNullException(nameof(value)), null, null);

    /// <summary>A binary key; the array is taken, not copied.</summary>
    public static Key FromBinary(byte[] value) => new(KeyType.Binary, 0, null, value ?? throw new ArgumentNullException(nameof(value)), null);

    /// <summary>An array key; the array is taken, not copied.</summary>
    public static Key FromArray(Key[] items) => new(KeyType.Array, 0, null, null, items ?? throw new ArgumentNullException(nameof(items)));

    /// <summary>IndexedDB §2.4 "compare two keys". Returns a negative number, zero or a positive number.</summary>
    public static int Compare(Key a, Key b)
    {
        if (ReferenceEquals(a, b))
        {
            return 0;
        }
        if (a.Type != b.Type)
        {
            return a.Type < b.Type ? -1 : 1;
        }
        switch (a.Type)
        {
            case KeyType.Number:
            case KeyType.Date:
                return a.Number < b.Number ? -1 : a.Number > b.Number ? 1 : 0;
            case KeyType.String:
                return Math.Sign(string.CompareOrdinal(a.Text, b.Text));
            case KeyType.Binary:
                return a.Bytes.AsSpan().SequenceCompareTo(b.Bytes) switch { < 0 => -1, > 0 => 1, _ => 0 };
            default:
                {
                    var x = a.Items!;
                    var y = b.Items!;
                    int n = Math.Min(x.Length, y.Length);
                    for (int i = 0; i < n; i++)
                    {
                        int c = Compare(x[i], y[i]);
                        if (c != 0)
                        {
                            return c;
                        }
                    }
                    return x.Length < y.Length ? -1 : x.Length > y.Length ? 1 : 0;
                }
        }
    }

    /// <inheritdoc />
    public int CompareTo(Key? other) => other is null ? 1 : Compare(this, other);

    /// <inheritdoc />
    public bool Equals(Key? other) => other is not null && Compare(this, other) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Key k && Equals(k);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        switch (Type)
        {
            case KeyType.Number:
            case KeyType.Date:
                return HashCode.Combine((int)Type, Number == 0 ? 0.0 : Number);
            case KeyType.String:
                return string.GetHashCode(Text, StringComparison.Ordinal);
            case KeyType.Binary:
                {
                    var h = new HashCode();
                    h.AddBytes(Bytes);
                    return h.ToHashCode();
                }
            default:
                {
                    var h = new HashCode();
                    foreach (var k in Items!)
                    {
                        h.Add(k.GetHashCode());
                    }
                    return h.ToHashCode();
                }
        }
    }

    /// <inheritdoc />
    public override string ToString() => Type switch
    {
        KeyType.Number => Number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        KeyType.Date => "Date(" + Number.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
        KeyType.String => "\"" + Text + "\"",
        KeyType.Binary => "bin[" + Bytes!.Length + "]",
        _ => "[" + string.Join(",", (IEnumerable<Key>)Items!) + "]",
    };

    /// <summary>Serializes the key for storage. The form is self-describing and round-trips through <see cref="Decode"/>; it is not ordered.</summary>
    public byte[] Encode()
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        Write(w, this);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Reads a key from bytes the host storage returned. The input is untrusted: lengths are checked against what is left, nesting is
    /// limited to <see cref="MaxDepth"/>, and NaN is refused.
    /// </summary>
    /// <exception cref="InvalidDataException">The bytes are not a key.</exception>
    public static Key Decode(ReadOnlySpan<byte> data)
    {
        int pos = 0;
        var key = Read(data, ref pos, 0);
        if (pos != data.Length)
        {
            throw new InvalidDataException("trailing bytes after key");
        }
        return key;
    }

    private static void Write(BinaryWriter w, Key k)
    {
        w.Write((byte)k.Type);
        switch (k.Type)
        {
            case KeyType.Number:
            case KeyType.Date:
                w.Write(k.Number);
                break;
            case KeyType.String:
                w.Write(k.Text!.Length);
                foreach (char c in k.Text)
                {
                    w.Write((ushort)c);
                }
                break;
            case KeyType.Binary:
                w.Write(k.Bytes!.Length);
                w.Write(k.Bytes);
                break;
            default:
                w.Write(k.Items!.Length);
                foreach (var item in k.Items)
                {
                    Write(w, item);
                }
                break;
        }
    }

    private static Key Read(ReadOnlySpan<byte> d, ref int pos, int depth)
    {
        if (depth > MaxDepth || pos >= d.Length)
        {
            throw new InvalidDataException("key too deep or truncated");
        }
        var type = (KeyType)d[pos++];
        switch (type)
        {
            case KeyType.Number:
            case KeyType.Date:
                {
                    if (d.Length - pos < 8)
                    {
                        throw new InvalidDataException("truncated number");
                    }
                    double v = BitConverter.ToDouble(d[pos..]);
                    pos += 8;
                    if (double.IsNaN(v))
                    {
                        throw new InvalidDataException("NaN key");
                    }
                    return type == KeyType.Number ? FromNumber(v) : FromDate(v);
                }
            case KeyType.String:
                {
                    int len = ReadLength(d, ref pos, 2);
                    var chars = new char[len];
                    for (int i = 0; i < len; i++)
                    {
                        chars[i] = (char)(d[pos + 2 * i] | (d[pos + 2 * i + 1] << 8));
                    }
                    pos += len * 2;
                    return FromString(new string(chars));
                }
            case KeyType.Binary:
                {
                    int len = ReadLength(d, ref pos, 1);
                    var bytes = d.Slice(pos, len).ToArray();
                    pos += len;
                    return FromBinary(bytes);
                }
            case KeyType.Array:
                {
                    // Every member takes at least two bytes, so the count is bounded by what is left.
                    int count = ReadLength(d, ref pos, 2);
                    var items = new Key[count];
                    for (int i = 0; i < count; i++)
                    {
                        items[i] = Read(d, ref pos, depth + 1);
                    }
                    return FromArray(items);
                }
            default:
                throw new InvalidDataException("unknown key type");
        }
    }

    private static int ReadLength(ReadOnlySpan<byte> d, ref int pos, int unit)
    {
        if (d.Length - pos < 4)
        {
            throw new InvalidDataException("truncated length");
        }
        int len = BitConverter.ToInt32(d[pos..]);
        pos += 4;
        if (len < 0 || len > (d.Length - pos) / unit)
        {
            throw new InvalidDataException("length exceeds data");
        }
        return len;
    }
}
