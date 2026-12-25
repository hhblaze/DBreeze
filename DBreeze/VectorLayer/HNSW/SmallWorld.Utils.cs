/*
  Copyright https://github.com/wlou/HNSW.Net MIT License
  Copyright (C) 2012 dbreeze.tiesky.com / Oleksiy Solovyov / Ivars Sudmalis.
  It's a free software for those who think that it should be free.
*/

#if NET6FUNC || NET472

namespace DBreeze.HNSW
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.CodeAnalysis;
    using System.IO;
    using System.IO.Compression;
    using System.Linq;
    using System.Text;

    /// <content>
    /// The part with the auxiliary tools for hnsw algorithm.
    /// </content>
    internal partial class SmallWorld<TItem, TDistance> 
        where TDistance : IComparable<TDistance>
    {
        /// <summary>
        /// Distance is Lower Than.
        /// </summary>
        /// <param name="x">Left argument.</param>
        /// <param name="y">Right argument.</param>
        /// <returns>True if x &lt; y.</returns>
        [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "By Design")]
        public static bool DLt(TDistance x, TDistance y)
        {
            return x.CompareTo(y) < 0;
        }

        /// <summary>
        /// Distance is Greater Than.
        /// </summary>
        /// <param name="x">Left argument.</param>
        /// <param name="y">Right argument.</param>
        /// <returns>True if x &gt; y.</returns>
        [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "By Design")]
        public static bool DGt(TDistance x, TDistance y)
        {
            return x.CompareTo(y) > 0;
        }

        /// <summary>
        /// Distances are Equal.
        /// </summary>
        /// <param name="x">Left argument.</param>
        /// <param name="y">Right argument.</param>
        /// <returns>True if x == y.</returns>
        [SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "By Design")]
        public static bool DEq(TDistance x, TDistance y)
        {
            return x.CompareTo(y) == 0;
        }

        /// <summary>
        /// Runs breadth first search.
        /// </summary>
        /// <param name="entryPoint">The entry point.</param>
        /// <param name="level">The level of the graph where to run BFS.</param>
        /// <param name="visitAction">The action to perform on each node.</param>
        internal static void BFS(Node entryPoint, int level, Action<Node> visitAction)
        {
            var visitedIds = new HashSet<int>();
            var expansionQueue = new Queue<Node>(new[] { entryPoint });

            //while (expansionQueue.Any())
            while (expansionQueue.Count>0)
            {
                var currentNode = expansionQueue.Dequeue();
                if (!visitedIds.Contains(currentNode.Id))
                {
                    visitAction(currentNode);
                    visitedIds.Add(currentNode.Id);
                    foreach (var neighbour in currentNode.GetConnections(level))
                    {
                        expansionQueue.Enqueue(neighbour);
                    }
                }
            }
        }

        //public static byte[] CompressF(float[] data)
        //{            
        //    byte[] byteArray = new byte[data.Length * sizeof(float)];
        //    Buffer.BlockCopy(data, 0, byteArray, 0, byteArray.Length);

        //    using (var outputStream = new MemoryStream())
        //    {
        //        using (var compressionStream = new BrotliStream(outputStream, CompressionLevel.Fastest))
        //        {
        //            compressionStream.Write(byteArray, 0, byteArray.Length);
        //        }
        //        return outputStream.ToArray();
        //    }
        //}

        public static byte[] CompressF(float[] data)
        {
            byte[] byteArray = new byte[data.Length * sizeof(float)];
            Buffer.BlockCopy(data, 0, byteArray, 0, byteArray.Length);

            using (var outputStream = new MemoryStream())
            {
                using (var compressionStream = new GZipStream(outputStream, CompressionLevel.Fastest))
                {
                    compressionStream.Write(byteArray, 0, byteArray.Length);
                }
                return outputStream.ToArray();
            }
        }

#if DBREEZE_VECTOR_CYCLES
        // The trailer is a bounded size hint only. Read to the end through
        // GZipStream, including its checksum checks. A different length (e.g.
        // concatenated members) goes through the original streaming path.
        private static bool TryReadVector<T>(byte[] data, out T[] result) where T : unmanaged
        {
            result = null;
            if (data == null || data.Length < 18) return false;
            int bytes = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(data.Length - 4));
            int width = System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
            if (bytes <= 0 || bytes > 65536 || bytes % width != 0) return false;
            using var input = new MemoryStream(data, writable: false);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            result = new T[bytes / width];
            var remaining = System.Runtime.InteropServices.MemoryMarshal.AsBytes(result.AsSpan());
            while (!remaining.IsEmpty)
            {
                int read = gzip.Read(remaining);
                if (read == 0) return false;
                remaining = remaining.Slice(read);
            }
            return gzip.ReadByte() == -1;
        }
#endif

        public static float[] DecompressF(byte[] compressedData)
        {
#if DBREEZE_VECTOR_CYCLES
            if (TryReadVector(compressedData, out float[] vector)) return vector;
#endif
            using (var inputStream = new MemoryStream(compressedData))
            using (var decompressionStream = new GZipStream(inputStream, CompressionMode.Decompress))
            using (var outputStream = new MemoryStream())
            {
                decompressionStream.CopyTo(outputStream);

                byte[] byteArray = outputStream.ToArray();
                float[] floatArray = new float[byteArray.Length / sizeof(float)];
                Buffer.BlockCopy(byteArray, 0, floatArray, 0, byteArray.Length);

                return floatArray;
            }
        }

        //public static float[] DecompressF(byte[] compressedData)
        //{
        //    using (var inputStream = new MemoryStream(compressedData))
        //    using (var decompressionStream = new BrotliStream(inputStream, CompressionMode.Decompress))
        //    using (var outputStream = new MemoryStream())
        //    {
        //        decompressionStream.CopyTo(outputStream);

        //        byte[] byteArray = outputStream.ToArray();
        //        float[] floatArray = new float[byteArray.Length / sizeof(float)];
        //        Buffer.BlockCopy(byteArray, 0, floatArray, 0, byteArray.Length);

        //        return floatArray;
        //    }
        //}

        public static byte[] CompressD(double[] data)
        {           
            byte[] byteArray = new byte[data.Length * sizeof(double)];
            Buffer.BlockCopy(data, 0, byteArray, 0, byteArray.Length);

            using (var outputStream = new MemoryStream())
            {
                using (var compressionStream = new GZipStream(outputStream, CompressionLevel.Fastest))
                {
                    compressionStream.Write(byteArray, 0, byteArray.Length);
                }
                return outputStream.ToArray();
            }
        }

        public static double[] DecompressD(byte[] compressedData)
        {
#if DBREEZE_VECTOR_CYCLES
            if (TryReadVector(compressedData, out double[] vector)) return vector;
#endif
            using (var inputStream = new MemoryStream(compressedData))
            using (var decompressionStream = new GZipStream(inputStream, CompressionMode.Decompress))
            using (var outputStream = new MemoryStream())
            {
                decompressionStream.CopyTo(outputStream);

                byte[] byteArray = outputStream.ToArray();
                double[] doubleArray = new double[byteArray.Length / sizeof(double)];
                Buffer.BlockCopy(byteArray, 0, doubleArray, 0, byteArray.Length);

                return doubleArray;
            }

        }

    }
}
#endif