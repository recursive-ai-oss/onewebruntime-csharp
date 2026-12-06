using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace RecursiveAI.OneWebRuntime.Crypto;

/// <summary>
/// Galois/Counter Mode (NIST SP 800-38D) over the BCL's AES block cipher, for the parameters <see cref="AesGcm"/> does not take on every
/// platform: tags shorter than 96 bits (§5.2.1.2 allows 32, 64, 96, 104, 112, 120 and 128 bits) and ivs that are not 12 bytes (§5.2.1.1).
/// </summary>
/// <remarks>
/// A truncated tag is the leading bytes of the full 128-bit tag, so the output equals the 128-bit result cut to length. Decryption
/// recomputes the tag over the ciphertext and compares it in constant time before any plaintext is produced. Only the single-block
/// <c>Aes.EncryptEcb</c> primitive is used; counter blocks are processed in bounded chunks.
/// </remarks>
internal static class GaloisCounterMode
{
    private const int BlockSize = 16;
    private const int ChunkBlocks = 256;

    /// <summary>Returns ciphertext followed by a tag of <paramref name="tagBytes"/> bytes (SP 800-38D §7.1).</summary>
    internal static byte[] Encrypt(byte[] key, byte[] iv, byte[]? additionalData, int tagBytes, byte[] plaintext)
    {
        using Aes aes = Aes.Create();
        aes.Key = key;
        byte[] h = EncryptBlock(aes, new byte[BlockSize]);
        byte[] j0 = InitialCounter(h, iv);
        byte[] result = new byte[checked(plaintext.Length + tagBytes)];
        Ctr(aes, j0, plaintext, result);
        byte[] tag = Tag(aes, h, j0, additionalData, result.AsSpan(0, plaintext.Length));
        tag.AsSpan(0, tagBytes).CopyTo(result.AsSpan(plaintext.Length));
        return result;
    }

    /// <summary>Verifies the trailing tag and returns the plaintext (SP 800-38D §7.2); throws <see cref="CryptographicException"/> on mismatch.</summary>
    internal static byte[] Decrypt(byte[] key, byte[] iv, byte[]? additionalData, int tagBytes, byte[] data)
    {
        if (data.Length < tagBytes)
        {
            throw new CryptographicException("The ciphertext is shorter than the authentication tag.");
        }

        int length = data.Length - tagBytes;
        using Aes aes = Aes.Create();
        aes.Key = key;
        byte[] h = EncryptBlock(aes, new byte[BlockSize]);
        byte[] j0 = InitialCounter(h, iv);
        byte[] expected = Tag(aes, h, j0, additionalData, data.AsSpan(0, length));
        if (!CryptographicOperations.FixedTimeEquals(expected.AsSpan(0, tagBytes), data.AsSpan(length, tagBytes)))
        {
            throw new CryptographicException("The authentication tag does not match.");
        }

        byte[] plain = new byte[length];
        Ctr(aes, j0, data.AsSpan(0, length), plain);
        return plain;
    }

    private static byte[] EncryptBlock(Aes aes, byte[] block) => aes.EncryptEcb(block, PaddingMode.None);

    // §7.1 step 2: J0 is iv || 0^31 || 1 for a 96-bit iv, otherwise GHASH of the padded iv and its bit length.
    private static byte[] InitialCounter(byte[] h, byte[] iv)
    {
        if (iv.Length == 0)
        {
            throw new CryptographicException("The iv must not be empty.");
        }

        byte[] j0 = new byte[BlockSize];
        if (iv.Length == 12)
        {
            iv.CopyTo(j0, 0);
            j0[15] = 1;
            return j0;
        }

        var ghash = new GHash(h);
        ghash.Update(iv);
        ghash.Finish(0, (ulong)iv.Length * 8);
        ghash.Result(j0);
        return j0;
    }

    private static byte[] Tag(Aes aes, byte[] h, byte[] j0, byte[]? additionalData, ReadOnlySpan<byte> ciphertext)
    {
        var ghash = new GHash(h);
        ghash.Update(additionalData);
        ghash.Update(ciphertext);
        ghash.Finish((ulong)(additionalData?.Length ?? 0) * 8, (ulong)ciphertext.Length * 8);
        byte[] s = new byte[BlockSize];
        ghash.Result(s);
        // T = MSB_t(GCTR(J0, S)): one counter block, so S xor E(K, J0).
        byte[] mask = EncryptBlock(aes, j0);
        for (int i = 0; i < BlockSize; i++)
        {
            s[i] ^= mask[i];
        }

        return s;
    }

    // GCTR from inc32(J0): the counter is the last 32 bits, wrapping mod 2^32 (§6.2).
    private static void Ctr(Aes aes, byte[] j0, ReadOnlySpan<byte> input, Span<byte> output)
    {
        uint counter = BinaryPrimitives.ReadUInt32BigEndian(j0.AsSpan(12));
        byte[] counters = new byte[ChunkBlocks * BlockSize];
        byte[] stream = new byte[counters.Length];
        int offset = 0;
        while (offset < input.Length)
        {
            int blocks = Math.Min(ChunkBlocks, (input.Length - offset + BlockSize - 1) / BlockSize);
            for (int b = 0; b < blocks; b++)
            {
                Span<byte> block = counters.AsSpan(b * BlockSize, BlockSize);
                j0.AsSpan(0, 12).CopyTo(block);
                counter++;
                BinaryPrimitives.WriteUInt32BigEndian(block.Slice(12), counter);
            }

            aes.EncryptEcb(counters.AsSpan(0, blocks * BlockSize), stream, PaddingMode.None);
            int n = Math.Min(blocks * BlockSize, input.Length - offset);
            for (int i = 0; i < n; i++)
            {
                output[offset + i] = (byte)(input[offset + i] ^ stream[i]);
            }

            offset += n;
        }
    }

    /// <summary>GHASH (§6.4): the running product with the hash subkey in GF(2^128); bit 0 is the most significant bit of the first byte.</summary>
    private struct GHash
    {
        private readonly ulong _hHi;
        private readonly ulong _hLo;
        private ulong _yHi;
        private ulong _yLo;

        internal GHash(byte[] h)
        {
            _hHi = BinaryPrimitives.ReadUInt64BigEndian(h);
            _hLo = BinaryPrimitives.ReadUInt64BigEndian(h.AsSpan(8));
            _yHi = 0;
            _yLo = 0;
        }

        /// <summary>Absorbs the bytes, zero-padding the last partial block.</summary>
        internal void Update(ReadOnlySpan<byte> data)
        {
            int i = 0;
            for (; i + BlockSize <= data.Length; i += BlockSize)
            {
                Absorb(BinaryPrimitives.ReadUInt64BigEndian(data.Slice(i)), BinaryPrimitives.ReadUInt64BigEndian(data.Slice(i + 8)));
            }

            if (i < data.Length)
            {
                byte[] pad = new byte[BlockSize];
                data.Slice(i).CopyTo(pad);
                Absorb(BinaryPrimitives.ReadUInt64BigEndian(pad), BinaryPrimitives.ReadUInt64BigEndian(pad.AsSpan(8)));
            }
        }

        internal void Finish(ulong aadBits, ulong textBits) => Absorb(aadBits, textBits);

        internal readonly void Result(byte[] destination)
        {
            BinaryPrimitives.WriteUInt64BigEndian(destination, _yHi);
            BinaryPrimitives.WriteUInt64BigEndian(destination.AsSpan(8), _yLo);
        }

        private void Absorb(ulong hi, ulong lo)
        {
            ulong xHi = _yHi ^ hi;
            ulong xLo = _yLo ^ lo;
            ulong zHi = 0, zLo = 0;
            ulong vHi = _hHi, vLo = _hLo;
            for (int i = 0; i < 128; i++)
            {
                ulong bit = i < 64 ? (xHi >> (63 - i)) & 1 : (xLo >> (127 - i)) & 1;
                ulong mask = 0 - bit;
                zHi ^= vHi & mask;
                zLo ^= vLo & mask;
                ulong carry = 0 - (vLo & 1);
                vLo = (vLo >> 1) | (vHi << 63);
                vHi = (vHi >> 1) ^ (0xE100000000000000UL & carry);
            }

            _yHi = zHi;
            _yLo = zLo;
        }
    }
}
