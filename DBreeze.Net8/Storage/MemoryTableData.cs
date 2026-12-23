using System;
using System.Runtime.CompilerServices;

namespace DBreeze.Storage
{
    // One logical byte address space per MSR. MSR holds the lock for the
    // complete operation, including copies that cross a page boundary.
    internal sealed class MemoryTableData : IDisposable
    {
        private const int InitialSize = 16 * 1024;
        private const int PageBits = 16;
        private const int PageSize = 1 << PageBits;
        private const int PageMask = PageSize - 1;
        private byte[][] _pages = [new byte[InitialSize]];
        private int _capacity = InitialSize;

        internal int EOF { get; private set; }

        public void Dispose()
        {
            _pages = null;
            _capacity = EOF = 0;
        }

        internal void Clear()
        {
            _pages = [new byte[InitialSize]];
            _capacity = InitialSize;
            EOF = 0;
        }

        internal void Append(ReadOnlySpan<byte> data, ReadOnlySpan<byte> key = default, ReadOnlySpan<byte> value = default)
        {
            int offset = EOF;
            int length = checked(data.Length + key.Length + value.Length);
            if (length > Array.MaxLength - offset)
                throw new ArgumentOutOfRangeException(nameof(data), "MemoryStorage capacity exceeds Array.MaxLength.");
            int end = offset + length;
            if (end > _capacity)
                Grow(end);

            CopyFrom(offset, data);
            CopyFrom(offset + data.Length, key);
            CopyFrom(offset + data.Length + key.Length, value);
            EOF = end;
        }

        private void Grow(int end)
        {
            // Keep the address limit of the previous fixed-step allocator.
            const int step = 500 * 1024;
            if (end > InitialSize + (Array.MaxLength - InitialSize) / step * step)
                throw new OutOfMemoryException("MemoryStorage capacity exceeds Array.MaxLength.");

            int required = ((end - 1) >> PageBits) + 1;
            if (_pages.Length < required)
                Array.Resize(ref _pages, Math.Max(required, _pages.Length * 2));

            // Only the initial small buffer ever needs copying. On allocation
            // failure all published bytes and EOF remain intact.
            if (_capacity == InitialSize)
            {
                Array.Resize(ref _pages[0], PageSize);
                _capacity = PageSize;
            }

            while ((_capacity >> PageBits) < required)
            {
                _pages[_capacity >> PageBits] = new byte[PageSize];
                _capacity += PageSize;
            }
        }

        internal byte[] Read(int offset, int count)
        {
            byte[] data = GC.AllocateUninitializedArray<byte>(count);
            ReadInto(offset, data);
            return data;
        }

        internal void ReadInto(int offset, Span<byte> destination)
        {
            if ((uint)offset > (uint)EOF || destination.Length > EOF - offset)
                throw new ArgumentOutOfRangeException(nameof(offset));

            while (!destination.IsEmpty)
            {
                int start = offset & PageMask;
                int length = Math.Min(PageSize - start, destination.Length);
                _pages[offset >> PageBits].AsSpan(start, length).CopyTo(destination);
                destination = destination.Slice(length);
                offset += length;
            }
        }

        internal void Overwrite(int offset, ReadOnlySpan<byte> data)
        {
            if ((uint)offset > (uint)EOF || data.Length > EOF - offset)
                throw new ArgumentOutOfRangeException(nameof(offset));
            CopyFrom(offset, data);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CopyFrom(int offset, ReadOnlySpan<byte> data)
        {
            while (!data.IsEmpty)
            {
                int start = offset & PageMask;
                int length = Math.Min(PageSize - start, data.Length);
                data.Slice(0, length).CopyTo(_pages[offset >> PageBits].AsSpan(start));
                data = data.Slice(length);
                offset += length;
            }
        }
    }
}
