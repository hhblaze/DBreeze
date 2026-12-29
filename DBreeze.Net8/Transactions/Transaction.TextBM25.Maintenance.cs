using System;
using System.Collections.Generic;
using System.Linq;
using DBreeze.TextBM25;
using static DBreeze.TextBM25.BM25;
using Block = System.Collections.Generic.SortedDictionary<long, uint[]>;

namespace DBreeze.Transactions;

public partial class Transaction
{
    private sealed class BMKeyComparer : IComparer<byte[]>
    {
        public int Compare(byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b);
    }

    // Compare independent sorted records, reporting every mismatch to the
    // repair stream or failing Verify at the first discrepancy.
    private static void CompareBM25(IEnumerable<BMStore.Entry> actual, IEnumerable<BMStore.Entry> expected,
        BMRuns repairs)
    {
        void Difference(byte[] key, byte[] value)
        {
            Require(repairs != null, Corrupt);
            repairs.Put(key, value);
        }

        using var rows = actual.GetEnumerator();
        bool more = rows.MoveNext();
        foreach (var wanted in expected)
        {
            while (more && rows.Current.Key.AsSpan().SequenceCompareTo(wanted.Key) < 0)
            {
                Difference(rows.Current.Key, []);
                more = rows.MoveNext();
            }
            if (more && rows.Current.Key.AsSpan().SequenceEqual(wanted.Key))
            {
                if (!rows.Current.Data.AsSpan().SequenceEqual(wanted.Data)) Difference(wanted.Key, wanted.Data);
                more = rows.MoveNext();
            }
            else Difference(wanted.Key, wanted.Data);
        }
        while (more)
        {
            Difference(rows.Current.Key, []);
            more = rows.MoveNext();
        }
    }

    private BM25Verification ReconstructBM25(string table, BMStore.Head h,
        SortedDictionary<string, ulong> counts, BMRuns repairs, bool replaceGraph = false)
    {
        var lengths = new ulong[h.Lengths.Length];
        using var expected = NewBMRuns(GetReadTableFromBuffer(table, out _));
        // A posting block ends at a 128-ID boundary. Pack it before reading
        // the next bucket, even when the entire index fits in memory.
        var blocks = new Dictionary<string, Block>(StringComparer.Ordinal);
        var masks = new SortedDictionary<byte[], byte[]>(new BMKeyComparer());
        byte[] lens = null;
        long bucket = -1;
        void FlushBucket()
        {
            if (bucket < 0) return;
            if (lens.AsSpan().IndexOfAnyExcept((byte)0) >= 0)
                expected.Put(BMStore.Suffix([BMStore.Length], (ulong)bucket), lens);
            foreach (var (word, block) in blocks)
                expected.Put(BMStore.Suffix(BMStore.Term(BMStore.Post, word), (ulong)bucket),
                    BMStore.Pack(block, lengths.Length));
            foreach (var (key, value) in masks) expected.Put(key, value);
            blocks.Clear();
            masks.Clear();
        }
        ulong count = 0, vectorCount = 0, delta = 0, queued = 0;
        foreach (var row in BMStore.Records(this, table, [BMStore.Doc], h))
        {
            var doc = Prepare(h.Schema, row.Document(), true);
            long next = doc.Id / BMStore.Width;
            if (next != bucket)
            {
                Require(next > bucket, Corrupt);
                FlushBucket();
                bucket = next;
                lens = new byte[512 * lengths.Length];
            }
            foreach (var key in BMStore.Facets(doc))
            {
                if (!masks.TryGetValue(key, out var bytes)) masks.Add(key, bytes = new byte[16]);
                int bit = (int)(doc.Id % 128);
                bytes[bit / 8] |= (byte)(1 << (bit % 8));
            }
            count++;
            if (doc.Vector != null)
            {
                vectorCount++;
                if (h.Graph != null && row.Revision > h.Indexed)
                {
                    delta++;
                    if (!replaceGraph) expected.Put(BMStore.Suffix([BMStore.Delta], (ulong)doc.Id), [1]);
                }
            }
            BMStore.SetLengths(lens, h.Schema, doc.Id, doc);
            for (int i = 0; i < lengths.Length; i++)
                lengths[i] = checked(lengths[i] + (ulong)(doc.Fields.GetValueOrDefault(h.Schema.Fields[i].Name)?.Length ?? 0));
            foreach (var (word, pairs) in BMStore.Frequencies(h, doc))
            {
                if (!blocks.TryGetValue(word, out var block)) blocks.Add(word, block = new Block());
                block.Add(doc.Id, pairs);
            }
        }
        FlushBucket();
        foreach (var row in BMStore.Records(this, table, [BMStore.Queued], h))
        {
            CheckBM25Queued(row, h.Schema);
            queued++;
        }
        Require(vectorCount == h.Vectors && delta == h.Delta && queued == h.Pending, Corrupt);

        // POST keys are in the same order as DF keys once the bucket suffix
        // is removed. Only the full stats API needs an in-memory vocabulary.
        using var dfs = expected.EmptyLike();
        ulong terms = 0;
        IEnumerable<BMStore.Entry> Derived()
        {
            byte[] term = null;
            ulong df = 0;
            void Emit()
            {
                if (term == null) return;
                if (counts != null) counts.Add(Utf8.GetString(term.AsSpan(3)), df);
                terms++;
                term[0] = BMStore.Df;
                dfs.Put(term, BMStore.FrequencyBytes(df));
            }
            foreach (var row in expected.Rows())
            {
                if (row.Key[0] == BMStore.Post)
                {
                    if (term == null || !row.Key.AsSpan(0, row.Key.Length - 8).SequenceEqual(term))
                    {
                        Emit();
                        term = row.Key[..^8];
                        df = 0;
                    }
                    df += (ulong)(row.Data.Length / (1 + 4 * lengths.Length));
                }
                yield return row;
            }
            Emit();
        }
        var actual = new[] { BMStore.Post, BMStore.Delta, BMStore.Facet, BMStore.Length }
            .SelectMany(tag => BMStore.Records(this, table, [tag], h));
        CompareBM25(actual, Derived(), repairs);
        CompareBM25(BMStore.Records(this, table, [BMStore.Df], h), dfs.Rows(), repairs);
        return new BM25Verification(h.Revision, count, lengths, terms);
    }

    /// <summary>Independently recompute live postings, lengths and document frequencies.</summary>
    public BM25Stats TextBM25Verify(string tableName)
    {
        var counts = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
        var result = VerifyBM25(tableName, counts);
        return new BM25Stats(result.Revision, result.Count, result.Lengths, counts);
    }

    /// <summary>Run all checks without returning a dictionary of every term.</summary>
    public BM25Verification TextBM25VerifySummary(string tableName) => VerifyBM25(tableName, null);

    private BM25Verification VerifyBM25(string tableName, SortedDictionary<string, ulong> counts)
    {
        using var h = BMStore.Read(this, tableName);
        BMStore.VerifyPages(this, tableName, h);
        var result = ReconstructBM25(tableName, h, counts, null);
        Require(result.Count == h.Count && result.Lengths.SequenceEqual(h.Lengths), Corrupt);
        Require(h.Graph == null || Count(h.Graph) > 0, Corrupt);
        return result;
    }

    /// <summary>Reconstruct postings at commit. Reserve the optional new graph name with the index.</summary>
    public void TextBM25Rebuild(string tableName, string graphTable = null)
    {
        var draft = StageBM25(tableName);
        if (graphTable != null)
        {
            Require(graphTable != tableName && graphTable.Length > 0 && draft.Base.Schema.Dimension > 0);
            GetWriteTableFromBuffer(graphTable);
            Require(Count(graphTable) == 0 && !bm25.ContainsKey(graphTable), "SchemaMismatch");
            draft.Graph = graphTable;
        }
        draft.Rebuild = true;
    }

    /// <summary>Mark retired pages that no remaining query can observe as immediately reusable.</summary>
    public int TextBM25Compact(string tableName)
    {
        GetWriteTableFromBuffer(tableName);
        var h = BMStore.Persisted(this, tableName);
        return BMStore.Compact(this, tableName, h, BMStore.Active(this, tableName));
    }

    private void PublishBM25Part(string table, BMStore.Head h, ulong original)
    {
        if (h.Changes.Count == 0) return;
        // New readers may still acquire the old head until the transaction commits.
        new BMStore.PageWriter(this, table, h, [.. BMStore.Active(this, table), original]).Publish();
    }

    private List<string> bm25Wake;

    private void PrepareBM25()
    {
        try { PrepareBM25Tables(bm25); }
        finally { DiscardBM25(); }
    }

    private static IEnumerable<List<BMStore.Entry>> BMChunks(IEnumerable<BMStore.Entry> rows)
    {
        var chunk = new List<BMStore.Entry>();
        int bytes = 0;
        foreach (var row in rows)
        {
            chunk.Add(row);
            bytes += row.Data.Length;
            if (chunk.Count < BMChunk && bytes < BMChunkBytes) continue;
            yield return chunk;
            chunk.Clear();
            bytes = 0;
        }
        if (chunk.Count > 0) yield return chunk;
    }

    private void PrepareBM25Tables(Dictionary<string, BMDraft> pending)
    {
        foreach (var (table, draft) in pending)
        {
            var h = draft.Base.Copy();
            bool wake = false;
            foreach (var chunk in BMChunks(draft.Docs.Rows()))
            {
                wake |= ApplyBM25(table, h, chunk, draft.Base);
                PublishBM25Part(table, h, draft.Base.Revision);
            }
            if (wake)
            {
                if (tsh?.HasEditsFor(table) == true)
                    throw new InvalidOperationException("WABI and BM25 require separate tables.");
                (bm25Wake ??= new()).Add(table);
            }
            if (draft.Rebuild)
            {
                using var replacement = draft.Docs.EmptyLike();
                var stats = ReconstructBM25(table, h, null, replacement, draft.Graph != null);
                h.Count = stats.Count;
                h.Lengths = stats.Lengths;
                if (h.Revision == draft.Base.Revision) h.Revision = checked(h.Revision + 1);
                int repairBytes = 0;
                foreach (var row in replacement.Rows())
                {
                    h.Changes.Add(row.Key, row.Data);
                    repairBytes += row.Key.Length + row.Data.Length;
                    if (h.Changes.Count >= BMChunk || repairBytes >= BMChunkBytes)
                    {
                        PublishBM25Part(table, h, draft.Base.Revision);
                        repairBytes = 0;
                    }
                }
                if (draft.Graph != null)
                {
                    Require(!pending.ContainsKey(draft.Graph) && Count(draft.Graph) == 0, "SchemaMismatch");
                    var vectors = new List<(long, double[])>();
                    ulong inserted = 0;
                    foreach (var row in BMStore.Records(this, table, [BMStore.Doc], h))
                    {
                        var doc = row.Document();
                        if (doc.Vector == null) continue;
                        vectors.Add((doc.Id, doc.Vector));
                        inserted++;
                        if (vectors.Count == 1000)
                        {
                            VectorsInsert(draft.Graph, vectors);
                            vectors.Clear();
                        }
                    }
                    if (vectors.Count != 0) VectorsInsert(draft.Graph, vectors);
                    Require(inserted == h.Vectors, Corrupt);
                    h.Graph = inserted == 0 ? null : draft.Graph;
                    h.Indexed = h.Revision;
                    h.Delta = 0;
                }
            }
            if (draft.Create || h.Revision != draft.Base.Revision)
            {
                PublishBM25Part(table, h, draft.Base.Revision);
                BMStore.Save(this, table, h);
            }
        }
    }
}
