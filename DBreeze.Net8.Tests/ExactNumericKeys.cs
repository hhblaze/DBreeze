// Include in a .NET 8 application using separately named exact numeric indexes.
// Never mix these keys with DBreeze's built-in float, double or decimal keys.
using System;
using System.Buffers.Binary;

namespace DBreeze.Deployment;

internal static class ExactNumericKeys
{
    // Signed integer order is already preserved by DBreeze. Reverse the
    // magnitude field on the negative side and give both zeros the same key.
    internal static long DoubleKey(double value)
    {
        if (!double.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        long bits = value == 0 ? 0 : BitConverter.DoubleToInt64Bits(value);
        return bits < 0 ? bits ^ long.MaxValue : bits;
    }

    internal static double ReadDouble(long key)
    {
        double value = BitConverter.Int64BitsToDouble(key < 0 ? key ^ long.MaxValue : key);
        if (!double.IsFinite(value) || key == -1) throw new FormatException();
        return value;
    }

    internal static int SingleKey(float value)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        int bits = value == 0 ? 0 : BitConverter.SingleToInt32Bits(value);
        return bits < 0 ? bits ^ int.MaxValue : bits;
    }

    internal static float ReadSingle(int key)
    {
        float value = BitConverter.Int32BitsToSingle(key < 0 ? key ^ int.MaxValue : key);
        if (!float.IsFinite(value) || key == -1) throw new FormatException();
        return value;
    }

    private static readonly UInt128[] Powers = BuildPowers();

    private static UInt128[] BuildPowers()
    {
        var powers = new UInt128[30];
        powers[0] = 1;
        for (int i = 1; i < powers.Length; i++) powers[i] = powers[i - 1] * 10;
        return powers;
    }

    // One sign bit, six exponent bits and a 97-bit decimal significand.
    // Equal values have equal keys even when their original scales differ.
    internal static byte[] DecimalKey(decimal value)
    {
        Span<int> b = stackalloc int[4];
        decimal.GetBits(value, b);
        UInt128 v = unchecked(((UInt128)(uint)b[2] << 64) | ((ulong)(uint)b[1] << 32) | (uint)b[0]);
        byte[] key = new byte[13];
        if (v == 0) { key[0] = 128; return key; }

        int lo = 1, hi = 29;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (v < Powers[mid]) hi = mid;
            else lo = mid + 1;
        }
        int rank = lo + 28 - value.Scale;
        UInt128 m = v * Powers[29 - lo];
        int mask = b[3] >> 31;
        unchecked
        {
            key[0] = (byte)((128 | (rank << 1) | (int)(m >> 96)) ^ mask);
            BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(1), (uint)(m >> 64) ^ (uint)mask);
            BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(5), (ulong)m ^ (ulong)mask);
        }
        return key;
    }

    internal static decimal ReadDecimal(ReadOnlySpan<byte> key)
    {
        if (key.Length != 13) throw new FormatException();
        int mask = (key[0] >> 7) - 1;
        int header = unchecked((byte)(key[0] ^ mask));
        int rank = (header >> 1) & 63;
        UInt128 m = unchecked(((UInt128)(header & 1) << 96)
            | ((UInt128)(BinaryPrimitives.ReadUInt32BigEndian(key[1..]) ^ (uint)mask) << 64)
            | (BinaryPrimitives.ReadUInt64BigEndian(key[5..]) ^ (ulong)mask));
        if (rank == 0 && m == 0 && mask == 0) return 0m;
        if (rank is < 1 or > 57 || m < Powers[28] || m >= Powers[29])
            throw new FormatException();

        int scale = 57 - rank;
        // Split at 34 bits. The upper 63 bits fit in a ulong and the
        // remainder times 2^34 plus the low bits stays below 10^9 * 2^34.
        const ulong group = 1_000_000_000, lowMask = (1UL << 34) - 1;
        while (scale != 0 && (m & 1) == 0)
        {
            ulong upper = (ulong)(m >> 34);
            ulong lower = ((upper % group) << 34) | (unchecked((ulong)m) & lowMask);
            uint tail = (uint)(lower % group);
            if (tail % 10 != 0) break;
            UInt128 prefix = ((UInt128)(upper / group) << 34) | (lower / group);
            if (tail == 0 && scale >= 9)
            {
                m = prefix;
                scale -= 9;
                continue;
            }

            // Only part of the last group can be removed.
            int removed = 0;
            do
            {
                tail /= 10;
                removed++;
            }
            while (removed < scale && tail % 10 == 0);
            m = prefix * Powers[9 - removed] + tail;
            scale -= removed;
            break;
        }
        if (scale > 28 || m >> 96 != 0) throw new FormatException();
        return unchecked(new decimal((int)m, (int)(m >> 32), (int)(m >> 64), mask != 0, (byte)scale));
    }
}
