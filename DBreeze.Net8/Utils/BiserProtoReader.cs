using System;
using System.Text;

namespace DBreeze.Utils
{
    // Biser's PROTO collections contain consecutive unsigned varints and byte runs.
    // The span always starts at the next field, including after a zero-length run.
    internal ref struct BiserProtoReader
    {
        private ReadOnlySpan<byte> remaining;

        internal BiserProtoReader(byte[] bytes) => remaining = bytes;

        internal bool HasData => !remaining.IsEmpty;

        internal void ReadListTag()
        {
            if (remaining[0] != 0x0A)
                throw new FormatException("Invalid Biser byte list tag.");
            remaining = remaining[1..];
        }

        internal uint ReadUInt32()
        {
            var bytes = remaining;
            uint result = 0;
            for (int i = 0; i < bytes.Length; i++)
            {
                uint b = bytes[i];
                // Four groups use 28 bits. Only four bits remain in the fifth.
                if (i == 4 && b > 0x0F)
                    throw new FormatException("Biser varint exceeds UInt32.");
                result |= (b & 0x7Fu) << (7 * i);
                if (b < 0x80)
                {
                    remaining = bytes[(i + 1)..];
                    return result;
                }
            }
            throw new FormatException("Incomplete Biser varint.");
        }

        // Every list or set entry consumes at least one byte, even an empty array.
        internal int ReadSize()
        {
            uint size = ReadUInt32();
            if (size > (uint)remaining.Length)
                throw new FormatException("Incomplete Biser collection or byte sequence.");
            return (int)size;
        }

        private ReadOnlySpan<byte> ReadPayload()
        {
            int length = ReadSize();
            var payload = remaining[..length];
            remaining = remaining[length..];
            return payload;
        }

        internal string ReadKey() => Encoding.UTF8.GetString(ReadPayload());

        internal byte[] ReadBytes(bool nullWhenEmpty = false)
        {
            var bytes = ReadPayload();
            return nullWhenEmpty && bytes.IsEmpty ? null : bytes.ToArray();
        }
    }
}
