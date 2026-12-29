using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using static System.Buffers.Binary.BinaryPrimitives;
using static DBreeze.TextBM25.BM25;

namespace DBreeze.Transactions;

public partial class Transaction
{
    // Private ordered buffers. Only a local disk table may spill. A run is
    // readable only while its owner is alive and is never needed for recovery.
    private sealed class BMRuns(string folder, long limit, bool indexed = false) : IDisposable
    {
        private const int FanIn = 8;
        private sealed record Run(FileStream File, int Level, List<(byte[] Key, long Offset)> Index, long End);
        private readonly List<Run> runs = new();
        private SortedDictionary<byte[], byte[]> tail = new(new BMKeyComparer());
        private long bytes;
        internal bool Empty => tail.Count == 0 && runs.Count == 0;
        private bool Spilled => runs.Count != 0;
        // A multi-chunk view can exceed the threshold even if its input fits.
        internal bool NeedsOverlay => folder != null && (Spilled || tail.Count > BMChunk || bytes >= BMChunkBytes);
        internal BMRuns Overlay() => new(folder, limit, true);
        internal BMRuns EmptyLike() => new(folder, limit);

        internal void Put(byte[] key, byte[] value)
        {
            if (tail.TryGetValue(key, out var old)) bytes -= old.Length;
            else bytes += key.Length + 96;
            tail[key] = value;
            bytes += value.Length;
            if (folder != null && bytes >= limit) Flush();
        }

        // A failed batch must not expose a prefix to a subsequent Commit.
        // Perform all fallible I/O before transferring ownership.
        internal void Append(BMRuns other)
        {
            if (Empty)
            {
                // Transfer a validated batch once, including its in-memory tail.
                runs.AddRange(other.runs);
                other.runs.Clear();
                (tail, other.tail) = (other.tail, tail);
                (bytes, other.bytes) = (other.bytes, 0);
                return;
            }
            if (folder != null && (other.runs.Count != 0 || bytes + other.bytes >= limit))
            {
                Flush();
                if (other.runs.Count != 0)
                {
                    // Keep equal-level runs adjacent across large calls.
                    runs.Add(Write(other.Rows(), 0));
                    return;
                }
            }
            foreach (var (key, value) in other.tail) Put(key, value);
        }

        private static byte[] ReadPart(FileStream file, long end)
        {
            Span<byte> size = stackalloc byte[4];
            file.ReadExactly(size);
            int length = ReadInt32LittleEndian(size);
            Require(length is >= 0 and <= (1 << 30) && length <= end - file.Position, Corrupt);
            byte[] data = new byte[length];
            file.ReadExactly(data);
            return data;
        }

        private static IEnumerable<BMStore.Entry> Read(Run run) => Scan(run, null);

        // Independent logical offsets allow a posting cursor to coexist
        // with point lookups and other cursors inside one owner transaction.
        private static IEnumerable<BMStore.Entry> Scan(Run run, byte[] prefix)
        {
            long pos = 0;
            if (prefix != null)
            {
                int lo = 0, hi = run.Index.Count;
                while (lo < hi)
                {
                    int mid = lo + (hi - lo) / 2;
                    if (run.Index[mid].Key.AsSpan().SequenceCompareTo(prefix) <= 0) lo = mid + 1;
                    else hi = mid;
                }
                if (lo > 0) pos = run.Index[lo - 1].Offset;
            }
            var file = run.File;
            while (pos < run.End)
            {
                if (file.Position != pos) file.Position = pos;
                byte[] key = ReadPart(file, run.End);
                byte[] value = ReadPart(file, run.End);
                pos = file.Position;
                if (prefix != null)
                {
                    if (key.AsSpan().SequenceCompareTo(prefix) < 0) continue;
                    if (!key.AsSpan().StartsWith(prefix)) yield break;
                }
                yield return new BMStore.Entry(key, value);
            }
        }

        internal bool Find(byte[] key, out byte[] data)
        {
            if (tail.TryGetValue(key, out data)) return true;
            for (int i = runs.Count - 1; i >= 0; i--)
            {
                var run = runs[i];
                if (run.Index[0].Key.AsSpan().SequenceCompareTo(key) > 0) continue;
                var row = Scan(run, key).FirstOrDefault();
                if (row != null && row.Key.AsSpan().SequenceEqual(key))
                {
                    data = row.Data;
                    return true;
                }
            }
            return false;
        }

        internal IEnumerable<BMStore.Entry> Prefix(byte[] prefix) =>
            Merge(runs.Select(r => Scan(r, prefix)).Append(Tail().Where(e => e.Key.AsSpan().StartsWith(prefix))));

        private static void WritePart(FileStream file, byte[] bytes)
        {
            Span<byte> size = stackalloc byte[4];
            WriteInt32LittleEndian(size, bytes.Length);
            file.Write(size);
            file.Write(bytes);
        }

        private Run Write(IEnumerable<BMStore.Entry> rows, int level)
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
                BufferSize = 65536, Options = FileOptions.DeleteOnClose | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var file = new FileStream(Path.Combine(folder, $".dbreeze-bm25-{Guid.NewGuid():N}.tmp"), options);
            try
            {
                var index = indexed ? new List<(byte[], long)>() : null;
                long next = 0;
                foreach (var row in rows)
                {
                    if (indexed && file.Position >= next)
                    {
                        index.Add((row.Key, file.Position));
                        next = file.Position + 8192;
                    }
                    WritePart(file, row.Key);
                    WritePart(file, row.Data);
                }
                file.Flush();
                return new Run(file, level, index, file.Position);
            }
            catch { file.Dispose(); throw; }
        }

        private void Flush()
        {
            if (tail.Count != 0)
            {
                runs.Add(Write(Tail(), 0));
                tail.Clear();
                bytes = 0;
            }
            while (runs.Count >= FanIn)
            {
                int start = runs.Count - FanIn, level = runs[start].Level;
                if (runs.Skip(start).Any(r => r.Level != level)) break;
                var next = Write(Merge(runs.Skip(start).Select(Read)), level + 1);
                for (int i = start; i < runs.Count; i++) runs[i].File.Dispose();
                runs.RemoveRange(start, FanIn);
                runs.Add(next);
            }
        }

        private IEnumerable<BMStore.Entry> Tail()
        {
            foreach (var (k, v) in tail) yield return new BMStore.Entry(k, v);
        }

        internal IEnumerable<BMStore.Entry> Rows() =>
            runs.Count == 0 ? Tail() : Merge(runs.Select(Read).Append(Tail()));

        // All streams are ordered by key. For equal keys the newest run wins.
        private static IEnumerable<BMStore.Entry> Merge(IEnumerable<IEnumerable<BMStore.Entry>> inputs)
        {
            var cursors = inputs.Select(x => x.GetEnumerator()).ToArray();
            var active = new bool[cursors.Length];
            try
            {
                for (int i = 0; i < cursors.Length; i++) active[i] = cursors[i].MoveNext();
                while (true)
                {
                    BMStore.Entry next = null;
                    for (int i = 0; i < cursors.Length; i++)
                    {
                        if (!active[i]) continue;
                        var row = cursors[i].Current;
                        if (next == null || row.Key.AsSpan().SequenceCompareTo(next.Key) <= 0) next = row;
                    }
                    if (next == null) yield break;
                    yield return next;
                    for (int i = 0; i < cursors.Length; i++)
                        if (active[i] && cursors[i].Current.Key.AsSpan().SequenceEqual(next.Key))
                            active[i] = cursors[i].MoveNext();
                }
            }
            finally { foreach (var cursor in cursors) cursor.Dispose(); }
        }

        public void Dispose()
        {
            foreach (var run in runs) run.File.Dispose();
            runs.Clear();
            tail.Clear();
        }
    }

    private BMRuns NewBMRuns(DBreeze.LianaTrie.LTrie table) => new(
        BMFolder(table), _transactionUnit.TransactionsCoordinator._engine.Configuration.BM25SortBufferSize);

    private static string BMFolder(DBreeze.LianaTrie.LTrie table) =>
        table?.Storage is DBreeze.Storage.StorageLayer layer && layer.IsLocalDisk
            ? Path.GetDirectoryName(Path.GetFullPath(layer.Table_FileName)) : null;
}
