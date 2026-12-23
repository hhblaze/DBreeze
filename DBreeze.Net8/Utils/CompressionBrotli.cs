#if NET6FUNC
using System;
using System.Collections.Generic;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DBreeze.Utils
{
    public static class CompressionBrotli
    {
        //
        // Summary:
        //     Doesn't use Try catch inside only for NET6 and higher
        //
        // Parameters:
        //   data:
        //
        //   compressionLevel:
        public static byte[] CompressBytesBrotliDBreeze(this byte[] data, CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            using MemoryStream memoryStream = new MemoryStream();
            using (BrotliStream brotliStream = new BrotliStream(memoryStream, compressionLevel))
            {
                brotliStream.WriteAsync(data, 0, data.Length);
            }

            return memoryStream.ToArray();
        }

        //
        // Summary:
        //     Doesn't use Try catch inside only for NET6 and higher
        //
        // Parameters:
        //   data:
        public static byte[] DecompressBytesBrotliDBreeze(this byte[] data)
        {
            return CompressedInput.Brotli(data, default);
        }

        //
        // Parameters:
        //   bytes:
        //
        //   compressionLevel:
        //
        //   cancel:
        public static async Task<byte[]> CompressBytesAsyncBrotliDBreeze(byte[] bytes, CompressionLevel compressionLevel = CompressionLevel.Optimal, CancellationToken cancel = default(CancellationToken))
        {
            using MemoryStream outputStream = new MemoryStream();
            using (BrotliStream compressionStream = new BrotliStream(outputStream, compressionLevel))
            {
                await compressionStream.WriteAsync(bytes, 0, bytes.Length, cancel);
            }

            return outputStream.ToArray();
        }

        //
        // Parameters:
        //   originalFileName:
        //
        //   compressedFileName:
        //
        //   compressionLevel:
        public static void CompressFileBrotliDBreeze(string originalFileName, string compressedFileName, CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            CompressFileAsyncBrotliDBreeze(originalFileName, compressedFileName, default(CancellationToken), compressionLevel).GetAwaiter().GetResult();
        }

        //
        // Parameters:
        //   originalFileName:
        //
        //   compressedFileName:
        //
        //   cancel:
        //
        //   compressionLevel:
        public static async Task CompressFileAsyncBrotliDBreeze(string originalFileName, string compressedFileName, CancellationToken cancel = default(CancellationToken), CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            using FileStream originalStream = File.Open(originalFileName, FileMode.Open);
            if ((uint)compressionLevel > (uint)CompressionLevel.SmallestSize)
                throw new ArgumentException("Enum value was out of legal range.", nameof(compressionLevel));

            if (cancel.CanBeCanceled)
            {
                await BrotliFileOutput.TransformAsync(originalStream, compressedFileName, cancel, compressionLevel).ConfigureAwait(false);
                return;
            }

            using FileStream compressedStream = new FileStream(compressedFileName, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 1);
            await CompressStreamAsyncBrotliDBreeze(originalStream, compressedStream, cancel, compressionLevel).ConfigureAwait(false);
        }

        //
        // Parameters:
        //   originalStream:
        //
        //   compressedStream:
        public static void CompressStreamBrotliDBreeze(Stream originalStream, Stream compressedStream, CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            CompressStreamAsyncBrotliDBreeze(originalStream, compressedStream, default(CancellationToken), compressionLevel).GetAwaiter().GetResult();
        }

        //
        // Parameters:
        //   originalStream:
        //
        //   compressedStream:
        //
        //   cancel:
        //
        //   compressionLevel:
        public static async Task CompressStreamAsyncBrotliDBreeze(Stream originalStream, Stream compressedStream, CancellationToken cancel = default(CancellationToken), CompressionLevel compressionLevel = CompressionLevel.Optimal)
        {
            using BrotliStream compressor = new BrotliStream(compressedStream, compressionLevel);
            await originalStream.CopyToAsync(compressor, cancel);
        }

        //
        // Parameters:
        //   bytes:
        //
        //   cancel:
        public static Task<byte[]> DecompressBytesAsyncBrotliDBreeze(byte[] bytes, CancellationToken cancel = default(CancellationToken))
        {
            try
            {
                return Task.FromResult(CompressedInput.Brotli(bytes, cancel));
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                return Task.FromCanceled<byte[]>(cancel);
            }
            catch (Exception error)
            {
                return Task.FromException<byte[]>(error);
            }
        }

        //
        // Parameters:
        //   compressedFileName:
        //
        //   outputFileName:
        public static void DecompressFileBrotliDBreeze(string compressedFileName, string outputFileName)
        {
            DecompressFileAsyncBrotliDBreeze(compressedFileName, outputFileName).GetAwaiter().GetResult();
        }

        //
        // Parameters:
        //   compressedFileName:
        //
        //   outputFileName:
        //
        //   cancel:
        public static async Task DecompressFileAsyncBrotliDBreeze(string compressedFileName, string outputFileName, CancellationToken cancel = default(CancellationToken))
        {
            using FileStream compressedFileStream = File.Open(compressedFileName, FileMode.Open);
            await BrotliFileOutput.TransformAsync(compressedFileStream, outputFileName, cancel, null).ConfigureAwait(false);
        }

        //
        // Parameters:
        //   compressedStream:
        //
        //   outputStream:
        public static void DecompressStreamBrotliDBreeze(Stream compressedStream, Stream outputStream)
        {
            DecompressStreamAsyncBrotliDBreeze(compressedStream, outputStream).GetAwaiter().GetResult();
        }

        //
        // Parameters:
        //   compressedStream:
        //
        //   outputStream:
        //
        //   cancel:
        public static async Task DecompressStreamAsyncBrotliDBreeze(Stream compressedStream, Stream outputStream, CancellationToken cancel = default(CancellationToken))
        {
            ArgumentNullException.ThrowIfNull(compressedStream, "stream");
            if (!compressedStream.CanRead)
                throw new ArgumentException("The stream does not support reading.", "stream");
            using (compressedStream)
            {
                ArgumentNullException.ThrowIfNull(outputStream, "destination");
                if (!outputStream.CanWrite)
                {
                    if (!outputStream.CanRead)
                        throw new ObjectDisposedException("destination");
                    throw new NotSupportedException("The stream does not support writing.");
                }
                await CompressedInput.CopyBrotliAsync(compressedStream, outputStream, cancel).ConfigureAwait(false);
            }
        }
    }
}
#endif