using System;
using System.Runtime.CompilerServices;

namespace DBreeze.Utils
{
    // One logical view of the input. A nested collection saves its parent's
    // continuation by value, so leaving it never needs to scan unread items.
    internal struct BiserBinaryCursor
    {
        private readonly byte[] data;
        private int position;
        private int end;
        private uint prefix;
        private int prefixLength;
        private bool bounded;

        internal BiserBinaryCursor(byte[] data)
        {
            this.data = data;
            end = data?.Length ?? 0;
        }

        internal bool AtRootEnd => !bounded && Remaining == 0;
        internal int Remaining => end - position + prefixLength;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryRead(out byte value)
        {
            if (prefixLength != 0)
            {
                value = (byte)prefix;
                prefix >>= 8;
                prefixLength--;
                return true;
            }
            if (position < end)
            {
                value = data[position++];
                return true;
            }
            if (bounded) throw new FormatException("Biser field crosses the collection boundary.");
            value = 0;
            return false;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool TryReadDigit(out ulong value)
        {
            if (prefixLength == 0 && position < end)
            {
                byte first = data[position++];
                value = first < 128 ? first : ReadMultiByte(first);
                return true;
            }
            return ReadPrefixOrEnd(out value);
        }

        private bool ReadPrefixOrEnd(out ulong value)
        {
            bool found = TryRead(out byte first);
            value = first < 128 ? first : ReadMultiByte(first);
            return found;
        }

        private ulong ReadMultiByte(byte first)
        {
            ulong value = (ulong)(first & 127);
            for (int shift = 7; ; shift += 7)
            {
                if (!TryRead(out byte b)) throw new FormatException("Incomplete Biser varint.");
                if (shift == 63 && b > 1) throw new FormatException("Biser varint exceeds UInt64.");
                value |= (ulong)(b & 127) << shift;
                if (b < 128) return value;
            }
        }

        internal byte[] Read(int length)
        {
            if ((uint)length > (uint)Remaining) throw new FormatException("Incomplete Biser byte sequence.");
            if (length == 0) return Array.Empty<byte>();
            byte[] result = new byte[length];
            int i = 0;
            while (prefixLength != 0 && i < length)
                TryRead(out result[i++]);
            if (i < length)
            {
                Buffer.BlockCopy(data, position, result, i, length - i);
                position += length - i;
            }
            return result;
        }

        internal bool TryOpenCollection(bool isNullChecked, out BiserBinaryCursor resume)
        {
            resume = default;
            if (!isNullChecked && (!TryReadDigit(out ulong marker) || marker != 0)) return false;
            int before = Remaining;
            if (!TryReadDigit(out ulong length) || length > (ulong)Remaining)
                throw new FormatException("Incomplete Biser collection.");

            // Encoder.Add reserves one byte for the length. Each extra length
            // byte displaces one leading payload byte to the end of the frame.
            int moved = before - Remaining - 1;
            if (moved > 4 || (moved > 0 && length < (1UL << (7 * moved))))
                throw new FormatException("Invalid Biser collection length.");
            if (length == 0) return false;

            // Some bytes of this frame may still be in the parent's prefix.
            int inherited = Math.Min(prefixLength, (int)length);
            int contiguous = (int)length - inherited;
            if (contiguous < moved || moved + inherited > 4)
                throw new FormatException("Invalid Biser collection prefix.");

            resume = this;
            resume.position += contiguous;
            resume.prefixLength -= inherited;
            resume.prefix >>= 8 * inherited;

            end = resume.position - moved;
            for (int i = resume.position - 1; i >= end; i--)
                prefix = (prefix << 8) | data[i];
            prefixLength = moved + inherited;
            bounded = true;
            return true;
        }
    }
}
