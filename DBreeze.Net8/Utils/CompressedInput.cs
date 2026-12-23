using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

namespace DBreeze.Utils
{
    internal static class CompressedInput
    {
        private const int PageSize = 64 * 1024;

        internal static byte[] GZip(byte[] data)
        {
            ArgumentNullException.ThrowIfNull(data, "buffer");
            if (data.Length == 0) return null;

            using var gzip = new GZipStream(new GZipInput(data), CompressionMode.Decompress);
            var result = new Pages();
            try
            {
                int n;
                while ((n = gzip.Read(result.Available)) > 0)
                    result.Advance(n);
                return result.ToArray(empty: null);
            }
            finally { result.Release(); }
        }

        // GZipStream accepts concatenated members and ignores non-gzip trailing data.
        // On .NET 8 a zero-byte read can also finish a truncated member. At EOF
        // supply one non-header byte in a separate read. Between members it ends
        // lookahead. Inside a member it cannot complete a valid trailer (the high
        // size byte of a byte[] result cannot be FF). A further read is an error.
        private sealed class GZipInput : MemoryStream
        {
            private bool _end;

            internal GZipInput(byte[] data) : base(data, writable: false) { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = base.Read(buffer, offset, count);
                if (n != 0 || count == 0) return n;
                if (_end) throw new InvalidDataException("Incomplete GZip member.");
                _end = true;
                buffer[offset] = 0xff;
                return 1;
            }
        }

        internal static byte[] Brotli(byte[] data, CancellationToken cancel)
        {
            ArgumentNullException.ThrowIfNull(data, "buffer");
            cancel.ThrowIfCancellationRequested();
            if (data.Length == 0) return Array.Empty<byte>();

            var decoder = new BrotliDecoder();
            var result = new Pages();
            try
            {
                ReadOnlySpan<byte> input = data;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    OperationStatus status = decoder.Decompress(input, result.Available, out int used, out int written);
                    result.Advance(written);
                    if (status == OperationStatus.Done)
                        return result.ToArray(Array.Empty<byte>());
                    if (status != OperationStatus.DestinationTooSmall)
                        throw DecodeError(status);
                    input = input[used..];
                }
            }
            finally
            {
                decoder.Dispose();
                result.Release();
            }
        }

        // Callers own both streams. Do not fetch another block after Done, or
        // before draining output pending on a full destination buffer.
        internal static async Task CopyBrotliAsync(Stream source, Stream destination, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // Smaller blocks reduce the working set when both copies are in
            // memory. For files amortize system calls across a staging page.
            int block = source is MemoryStream ? 16 * 1024 : source is FileStream ? 128 * 1024 : PageSize;
            byte[] input = ArrayPool<byte>.Shared.Rent(block);
            byte[] output = null;
            int inputUsed = 0, outputUsed = 0;
            var decoder = default(BrotliDecoder);
            try
            {
                int count = await source.ReadAsync(input.AsMemory(0, block), cancel).ConfigureAwait(false);
                if (count == 0) return; // Historical empty input.
                inputUsed = count;
                output = ArrayPool<byte>.Shared.Rent(block);
                int offset = 0;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    OperationStatus status = decoder.Decompress(input.AsSpan(offset, count - offset),
                        output.AsSpan(0, block), out int used, out int written);
                    outputUsed = Math.Max(outputUsed, written);
                    if (status == OperationStatus.InvalidData) throw DecodeError(status);
                    if (written != 0)
                        await destination.WriteAsync(output.AsMemory(0, written), cancel).ConfigureAwait(false);
                    if (status == OperationStatus.Done) return;

                    offset += used;
                    if (status == OperationStatus.DestinationTooSmall) continue;
                    count = await source.ReadAsync(input.AsMemory(0, block), cancel).ConfigureAwait(false);
                    if (count == 0) throw DecodeError(status);
                    inputUsed = Math.Max(inputUsed, count);
                    offset = 0;
                }
            }
            finally
            {
                decoder.Dispose();
                Return(input, inputUsed);
                if (output != null) Return(output, outputUsed);
            }
        }

        private static void Return(byte[] page, int used)
        {
            page.AsSpan(0, used).Clear();
            ArrayPool<byte>.Shared.Return(page);
        }

        private static Exception DecodeError(OperationStatus status) =>
            status == OperationStatus.InvalidData
                ? new InvalidOperationException("Decoder ran into invalid data.")
                : new InvalidDataException("Incomplete Brotli stream.");

        // Rent according to actual output, independent of any declared size.
        // Only full pages enter the list. Small values require no list.
        private struct Pages
        {
            private List<byte[]> _full;
            private byte[] _page;
            private int _used;

            internal Span<byte> Available
            {
                get
                {
                    if (_used == PageSize)
                    {
                        (_full ??= new List<byte[]>()).Add(_page);
                        _page = null;
                        _used = 0;
                    }
                    _page ??= ArrayPool<byte>.Shared.Rent(PageSize);
                    return _page.AsSpan(_used, PageSize - _used);
                }
            }

            internal void Advance(int count) => _used += count;

            internal byte[] ToArray(byte[] empty)
            {
                if (_full == null)
                    return _used == 0 ? empty : _page.AsSpan(0, _used).ToArray();
                var result = GC.AllocateUninitializedArray<byte>(checked(_full.Count * PageSize + _used));
                int offset = 0;
                foreach (byte[] block in _full)
                {
                    block.AsSpan(0, PageSize).CopyTo(result.AsSpan(offset));
                    offset += PageSize;
                }
                _page.AsSpan(0, _used).CopyTo(result.AsSpan(offset));
                return result;
            }

            internal void Release()
            {
                if (_full != null)
                    foreach (byte[] page in _full) ArrayPool<byte>.Shared.Return(page, clearArray: true);
                if (_page != null) Return(_page, _used);
            }
        }
    }
}
