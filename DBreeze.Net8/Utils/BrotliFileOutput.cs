#if NET6FUNC
using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using DBreeze.Storage;

namespace DBreeze.Utils
{
    // Stage decoding until the end of the stream, and compression if cancellable.
    // Keep an existing file locked and write back through its original handle:
    // replacing its name would detach hard links and change file metadata.
    internal sealed class BrotliFileOutput : Stream
    {
        // A 1 MiB incompressible input can expand slightly. Bound each
        // operation to nine pooled pages, allocated only as data arrives.
        private const int PageSize = 128 * 1024;
        private const int MaxPages = 9;
        private List<byte[]> _pages;
        private readonly string _path;
        private byte[] _buffer;
        private int _count;
        private FileStream _spill;

        private BrotliFileOutput(string path)
        {
            _path = path;
            _buffer = ArrayPool<byte>.Shared.Rent(PageSize);
        }

        internal static async Task TransformAsync(FileStream source, string destination,
            CancellationToken cancel, CompressionLevel? level)
        {
            cancel.ThrowIfCancellationRequested();
            string path = Path.GetFullPath(destination);
            using FileStream existing = File.Exists(path) ? Open(path, FileMode.Open) : null;
            using var output = new BrotliFileOutput(path);
            if (level.HasValue)
            {
                using var encoder = new BrotliStream(output, level.Value, leaveOpen: true);
                await source.CopyToAsync(encoder, cancel).ConfigureAwait(false);
            }
            else
            {
                await CompressedInput.CopyBrotliAsync(source, output, cancel).ConfigureAwait(false);
            }

            DurabilityTestHooks.Hit("brotli.before-publish");
            if (output._spill != null)
                output._spill.Position = 0;

            // This is the last cancellation point. Once publication starts we
            // finish the write even if the caller subsequently cancels.
            cancel.ThrowIfCancellationRequested();
            using FileStream created = existing == null ? Open(path, FileMode.CreateNew) : null;
            FileStream target = existing ?? created;
            DurabilityTestHooks.Hit("brotli.publishing");
            output.WritePages(target);
            if (output._spill != null)
            {
                output.ReturnBuffer();
                await output._spill.CopyToAsync(target, PageSize, CancellationToken.None).ConfigureAwait(false);
            }
            if (existing != null && target.Length > target.Position)
                target.SetLength(target.Position);
        }

        private static FileStream Open(string path, FileMode mode) =>
            new FileStream(path, mode, FileAccess.Write, FileShare.None, bufferSize: 1);

        private void WritePages(FileStream destination)
        {
            if (_pages != null)
                foreach (byte[] page in _pages)
                    destination.Write(page, 0, PageSize);
            destination.Write(_buffer, 0, _count);
        }

        private bool TryBuffer(ReadOnlySpan<byte> data)
        {
            if (_spill != null)
                return false;
            int available = PageSize - _count;
            if (data.Length > available)
            {
                if (data.Length - available > PageSize || _pages?.Count == MaxPages - 1)
                {
                    // Only spool the tail. The prefix is ready to be written
                    // directly from the pool when the codec finishes.
                    string temp = Path.Combine(Path.GetDirectoryName(_path), Path.GetRandomFileName());
                    _spill = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                        1, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
                    DurabilityTestHooks.Hit("brotli.spill");
                    return false;
                }

                data[..available].CopyTo(_buffer.AsSpan(_count));
                data = data[available..];
                _count = PageSize;
                _pages ??= new List<byte[]>(MaxPages - 1);
                byte[] next = ArrayPool<byte>.Shared.Rent(PageSize);
                _pages.Add(_buffer);
                _buffer = next;
                _count = 0;
            }
            data.CopyTo(_buffer.AsSpan(_count));
            _count += data.Length;
            return true;
        }

        public override void Write(ReadOnlySpan<byte> data)
        {
            if (!TryBuffer(data))
                _spill.Write(data);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TryBuffer(data.Span) ? default : _spill.WriteAsync(data, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override void Flush() => _spill?.Flush();
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        private void ReturnBuffer()
        {
            if (_buffer == null) return;
            if (_pages != null)
            {
                foreach (byte[] page in _pages)
                    ArrayPool<byte>.Shared.Return(page, clearArray: true);
                _pages = null;
            }
            _buffer.AsSpan(0, _count).Clear();
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReturnBuffer();
                _spill?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
#endif
