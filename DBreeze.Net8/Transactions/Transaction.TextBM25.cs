using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DBreeze.TextBM25;
using static DBreeze.TextBM25.BM25;
using static System.Buffers.Binary.BinaryPrimitives;
using Block = System.Collections.Generic.SortedDictionary<long, uint[]>;

namespace DBreeze.Transactions;

public partial class Transaction
{
    private static partial class BMStore
    {
        internal const byte Doc = 1, Df = 2, Post = 3, Delta = 4, Facet = 5, Length = 6, Queued = 7;
        internal const long Width = 128;
        internal const string Owner = "DBreeze.BM25.Pages";
        internal static readonly byte[] Header = "\0DBreeze.BM25"u8.ToArray();
        private static readonly ConditionalWeakTable<object, Dictionary<string, Dictionary<ulong, int>>> Leases = new();
        private static Dictionary<string, Dictionary<ulong, int>> Registry(Transaction tx) =>
            Leases.GetOrCreateValue(tx._transactionUnit.TransactionsCoordinator);

        internal sealed class Head : IDisposable
        {
            public string Owner { get; set; }
            public BM25Definition Schema { get; set; }
            public ulong Revision { get; set; }
            public ulong Count { get; set; }
            public ulong[] Lengths { get; set; }
            public string Graph { get; set; }
            public ulong Indexed { get; set; }
            public ulong Vectors { get; set; }
            public ulong Delta { get; set; }
            public ulong Pending { get; set; }
            public ulong[] Root { get; set; }
            public int Depth { get; set; }
            public ulong[] Free { get; set; } = new ulong[Classes];
            internal SortedDictionary<byte[], byte[]> Changes = new(new BMKeyComparer());
            private Dictionary<string, Dictionary<ulong, int>> registry;
            private string table;
            internal BMRuns Overlay;
            internal Head Copy()
            {
                var copy = (Head)MemberwiseClone();
                copy.Lengths = (ulong[])Lengths.Clone();
                copy.Free = (ulong[])Free.Clone();
                copy.Changes = new(new BMKeyComparer());
                return copy;
            }
            internal void Pin(Transaction tx, string name)
            {
                registry = Registry(tx); table = name;
                lock (registry)
                {
                    if (!registry.TryGetValue(name, out var revisions)) registry.Add(name, revisions = new());
                    revisions[Revision] = revisions.GetValueOrDefault(Revision) + 1;
                }
            }
            public void Dispose()
            {
                Overlay?.Dispose();
                Overlay = null;
                var gate = registry;
                if (gate == null) return;
                lock (gate)
                {
                    var revisions = gate[table];
                    if (--revisions[Revision] == 0) revisions.Remove(Revision);
                    if (revisions.Count == 0) gate.Remove(table);
                    registry = null;
                }
            }
        }
        internal static ulong[] Active(Transaction tx, string name)
        {
            var map = Registry(tx);
            lock (map) return map.TryGetValue(name, out var v) ? v.Keys.ToArray() : [];
        }
        internal sealed record Entry(byte[] Key, byte[] Data)
        {
            internal long Id => ReadInt64BigEndian(Key.AsSpan(Key.Length - 8));
            internal ulong Revision => ReadUInt64BigEndian(Data);
            internal BM25Document Document()
            {
                Require(Key.Length == 9 && Data.Length > 8, Corrupt);
                var d = Decode<BM25Document>(Data.AsSpan(8));
                Require(d.Id >= 0 && Id == d.Id, Corrupt);
                return d;
            }
        }
        internal static T Decode<T>(ReadOnlySpan<byte> value) where T : class
        {
            try { return JsonSerializer.Deserialize<T>(value, Wire) ?? throw new InvalidDataException(Corrupt); }
            catch (JsonException ex) { throw new InvalidDataException(Corrupt, ex); }
        }
        internal static Head Persisted(Transaction tx, string name)
        {
            var value = tx.Select<byte[], byte[]>(name, Header).Value;
            Require(value != null, "IndexNotReady");
            var h = Decode<Head>(value);
            Require(h.Owner == Owner, "IncompatibleFormat");
            Validate(h.Schema);
            Require(h.Lengths?.Length == h.Schema.Fields.Length && h.Indexed <= h.Revision &&
                h.Vectors <= h.Count && h.Delta <= h.Vectors && h.Depth is >= 0 and <= 32 &&
                h.Free?.Length == Classes && (h.Root == null || h.Root.Length == 3), Corrupt);
            return h;
        }
        // Confirm the head after registration, before touching any of its
        // pages. This closes the race with a concurrent publication.
        internal static Head Read(Transaction tx, string name)
        {
            tx.EnsureTransactionOwner();
            if (tx.bm25 != null && tx.bm25.TryGetValue(name, out var pending))
                return tx.BMView(name, pending);
            while (true)
            {
                var h = Persisted(tx, name);
                h.Pin(tx, name);
                try
                {
                    var current = Persisted(tx, name);
                    if (current.Revision == h.Revision && current.Root.AsSpan().SequenceEqual(h.Root)) return h;
                }
                catch { h.Dispose(); throw; }
                h.Dispose();
            }
        }
        internal static void Save(Transaction tx, string name, Head h)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(h, Wire);
            int length = data.Length;
            Array.Resize(ref data, checked((length + 1023) / 1024 * 1024));
            data.AsSpan(length).Fill(32);
            tx.Insert(name, Header, data);
        }
        internal static byte[] Suffix(byte[] key, ulong n)
        {
            byte[] result = new byte[key.Length + 8];
            key.CopyTo(result, 0);
            WriteUInt64BigEndian(result.AsSpan(key.Length), n);
            return result;
        }
        internal static byte[] Term(byte kind, string term)
        {
            int length = Utf8.GetByteCount(term);
            byte[] key = new byte[3 + length];
            key[0] = kind;
            WriteUInt16BigEndian(key.AsSpan(1), checked((ushort)length));
            Utf8.GetBytes(term, key.AsSpan(3));
            return key;
        }


        internal static ulong Frequency(Transaction tx, string table, string term, Head h)
        {
            var row = Latest(tx, table, Term(Df, term), h);
            if (row == null) return 0;
            Require(row.Data.Length == 8, Corrupt);
            return ReadUInt64BigEndian(row.Data);
        }
        internal static Block Unpack(Entry r, int fields)
        {
            var block = new Block();
            if (r == null) return block;
            int width = 1 + 4 * fields;
            Require(r.Id >= 0 && r.Id <= long.MaxValue / Width && r.Data.Length % width == 0 && r.Data.Length / width <= Width, Corrupt);
            for (int pos = 0; pos < r.Data.Length; pos += width)
            {
                long id = r.Id * Width + r.Data[pos];
                Require(r.Data[pos] < Width && !block.ContainsKey(id), Corrupt);
                var values = new uint[fields];
                for (int i = 0; i < fields; i++) values[i] = ReadUInt32BigEndian(r.Data.AsSpan(pos + 1 + 4 * i));
                block.Add(id, values);
            }
            return block;
        }
        internal static byte[] Pack(Block block, int fields)
        {
            var bytes = new byte[block.Count * (1 + 4 * fields)];
            int at = 0;
            foreach (var (id, values) in block)
            {
                bytes[at++] = (byte)(id % Width);
                foreach (uint n in values)
                {
                    WriteUInt32BigEndian(bytes.AsSpan(at), n);
                    at += 4;
                }
            }
            return bytes;
        }
        internal static byte[] Lengths(Transaction tx, string table, Head h, long bucket)
        {
            var row = Latest(tx, table, Suffix([Length], (ulong)bucket), h);
            int size = 512 * h.Lengths.Length;
            if (row == null) return new byte[size];
            Require(row.Data.Length == size, Corrupt);
            return row.Data;
        }
        internal static void SetLengths(byte[] bytes, BM25Definition s, long id, BM25Document doc)
        {
            int at = (int)(id % Width) * s.Fields.Length;
            for (int i = 0; i < s.Fields.Length; i++)
                WriteUInt32BigEndian(bytes.AsSpan((at + i) * 4), (uint)(doc?.Fields.GetValueOrDefault(s.Fields[i].Name)?.Length ?? 0));
        }
        internal static Dictionary<string, uint[]> Frequencies(Head h, BM25Document doc)
        {
            var terms = new Dictionary<string, uint[]>(StringComparer.Ordinal);
            if (doc == null) return terms;
            for (int i = 0; i < h.Lengths.Length; i++)
            {
                if (!doc.Fields.TryGetValue(h.Schema.Fields[i].Name, out var tokens)) continue;
                foreach (string word in tokens)
                {
                    if (!terms.TryGetValue(word, out var tf)) terms.Add(word, tf = new uint[h.Lengths.Length]);
                    tf[i]++;
                }
            }
            return terms;
        }
        // Typed metadata uses one 128-bit mask per value and ID block.
        // A separate presence marker distinguishes missing and empty values.
        internal static byte[] MaskKey(string name, JsonNode value, long bucket)
        {
            string text = value == null ? "" : value.GetValueKind() == JsonValueKind.String
                ? value.GetValue<string>() : value.ToJsonString();
            Require(Utf8.GetByteCount(name) + Utf8.GetByteCount(text) <= 65513);
            return Suffix([.. Term(Facet, name), .. Term(value == null ? (byte)0 : (byte)1, text)], (ulong)bucket);
        }
        internal static SortedSet<byte[]> Facets(BM25Document doc)
        {
            var result = new SortedSet<byte[]>(new BMKeyComparer());
            if (doc != null)
                foreach (var (name, value) in doc.Meta)
                {
                    result.Add(MaskKey(name, null, doc.Id / Width));
                    result.Add(MaskKey(name, value, doc.Id / Width));
                }
            return result;
        }
        internal static UInt128 Mask(Transaction tx, string table, byte[] key, Head revision)
        {
            var row = Latest(tx, table, key, revision);
            if (row == null) return 0;
            Require(row.Data.Length == 16, Corrupt);
            return ReadUInt128LittleEndian(row.Data);
        }
        internal static UInt128 Allowed(Transaction tx, string table, Head rev, BM25Filter filter, long bucket)
        {
            UInt128 bits = UInt128.MaxValue;
            UInt128 Get(string k, JsonNode v) => Mask(tx, table, MaskKey(k, v, bucket), rev);
            foreach (var k in filter.Exists) bits &= Get(k, null);
            foreach (var (k, v) in filter.Eq) bits &= Get(k, v);
            foreach (var (k, values) in filter.OneOf)
            {
                UInt128 union = 0;
                foreach (var v in values) union |= Get(k, v);
                bits &= union;
            }
            return bits;
        }
        internal static byte[] FrequencyBytes(ulong n)
        {
            if (n == 0) return [];
            var bytes = new byte[8];
            WriteUInt64BigEndian(bytes, n);
            return bytes;
        }
    }


    private const int BMChunk = 4096, BMChunkBytes = 1024 * 1024;
    private const byte BMNow = 0, BMLater = 1, BMConsume = 2;

    private sealed class BMDraft(BMStore.Head head, bool create, BMRuns docs)
    {
        internal readonly BMStore.Head Base = head;
        internal readonly bool Create = create;
        internal readonly BMRuns Docs = docs;
        internal bool Rebuild;
        internal string Graph;
    }
    private Dictionary<string, BMDraft> bm25;

    private void DiscardBM25()
    {
        if (bm25 == null) return;
        var pending = bm25;
        bm25 = null;
        foreach (var draft in pending.Values) draft.Docs.Dispose();
    }

    private BMDraft StageBM25(string table, BM25Definition schema = null)
    {
        EnsureTransactionOwner();
        bm25 ??= new(StringComparer.Ordinal);
        if (!bm25.TryGetValue(table, out var draft))
        {
            var writable = GetWriteTableFromBuffer(table);
            bool empty = Count(table) == 0;
            BMStore.Head h;
            if (empty)
            {
                Require(schema != null, "IndexNotReady");
                h = new BMStore.Head
                {
                    Owner = BMStore.Owner,
                    Schema = BMStore.Decode<BM25Definition>(JsonSerializer.SerializeToUtf8Bytes(schema, Wire)),
                    Lengths = new ulong[schema.Fields.Length]
                };
            }
            else
            {
                Require(Select<byte[], byte[]>(table, BMStore.Header).Exists, "IncompatibleFormat");
                h = BMStore.Persisted(this, table);
            }
            draft = new BMDraft(h, empty, NewBMRuns(writable));
            bm25.Add(table, draft);
        }
        if (schema != null) Require(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(schema, Wire),
            JsonSerializer.SerializeToNode(draft.Base.Schema, Wire)), "SchemaMismatch");
        return draft;
    }
    /// <summary>Create or validate the profile of a dedicated BM25 table.</summary>
    /// <remarks>
    /// Commit once before ordinary inserts, or together with the initial documents.
    /// On disk, a matching call at startup preserves the existing index. Incompatible
    /// definitions fail with SchemaMismatch. Use a new table to change the profile.
    /// </remarks>
    public void TextBM25Create(string tableName, BM25Definition schema)
    {
        Validate(schema);
        StageBM25(tableName, schema);
    }

    /// <summary>Insert or fully replace a document, including its vector and metadata.</summary>
    public void TextBM25Insert(string tableName, BM25Document document) => TextBM25Insert(tableName, document, false);

    /// <summary>When deferred, publish the search changes on the background worker after commit.</summary>
    public void TextBM25Insert(string tableName, BM25Document document, bool deferredIndexing) =>
        TextBM25InsertBatch(tableName, [document], deferredIndexing);

    /// <summary>Validate the batch first. The last edit of an ID also selects its timing.</summary>
    public void TextBM25InsertBatch(string tableName, IEnumerable<BM25Document> documents) =>
        TextBM25InsertBatch(tableName, documents, false);

    public void TextBM25InsertBatch(string tableName, IEnumerable<BM25Document> documents, bool deferredIndexing)
    {
        var draft = StageBM25(tableName);
        using var batch = draft.Docs.EmptyLike();
        foreach (var d in documents)
        {
            var prepared = Prepare(draft.Base.Schema, d);
            foreach (var (name, value) in prepared.Meta) BMStore.MaskKey(name, value, 0);
            byte[] raw = JsonSerializer.SerializeToUtf8Bytes(prepared, Wire);
            batch.Put(BMStore.Suffix([], (ulong)prepared.Id), [deferredIndexing ? BMLater : BMNow, .. raw]);
        }
        draft.Docs.Append(batch);
    }

    /// <summary>Remove an indexed document if present.</summary>
    public void TextBM25Remove(string tableName, long id) => TextBM25Remove(tableName, id, false);

    public void TextBM25Remove(string tableName, long id, bool deferredIndexing) =>
        TextBM25RemoveBatch(tableName, [id], deferredIndexing);

    public void TextBM25RemoveBatch(string tableName, IEnumerable<long> ids) =>
        TextBM25RemoveBatch(tableName, ids, false);

    public void TextBM25RemoveBatch(string tableName, IEnumerable<long> ids, bool deferredIndexing)
    {
        var draft = StageBM25(tableName);
        using var batch = draft.Docs.EmptyLike();
        foreach (long id in ids)
        {
            Require(id >= 0);
            batch.Put(BMStore.Suffix([], (ulong)id), [deferredIndexing ? BMLater : BMNow]);
        }
        draft.Docs.Append(batch);
    }

    /// <summary>Number of distinct documents still awaiting background indexing.</summary>
    public ulong TextBM25Pending(string tableName)
    {
        using var h = BMStore.Read(this, tableName);
        return h.Pending;
    }

    private static void CheckBM25Queued(BMStore.Entry row, BM25Definition schema)
    {
        Require(row.Key.Length == 9 && row.Id >= 0 && row.Data is [BMLater, ..], Corrupt);
        if (row.Data.Length == 1) return;
        var doc = BMStore.Decode<BM25Document>(row.Data.AsSpan(1));
        Require(doc.Id == row.Id, Corrupt);
        Prepare(schema, doc, true);
    }

    internal bool ApplyBM25Queue(string table)
    {
        var draft = StageBM25(table);
        int bytes = 0;
        ulong count = 0;
        foreach (var row in BMStore.Records(this, table, [BMStore.Queued], draft.Base))
        {
            CheckBM25Queued(row, draft.Base.Schema);
            row.Data[0] = BMConsume; // private marker, never stored
            draft.Docs.Put(row.Key[1..], row.Data);
            bytes += row.Data.Length;
            if (++count == BMChunk || bytes >= BMChunkBytes) break;
        }
        Require(count <= draft.Base.Pending && (count > 0 || draft.Base.Pending == 0), Corrupt);
        return count < draft.Base.Pending;
    }

    private BMStore.Head BMView(string table, BMDraft draft)
    {
        var h = draft.Base.Copy();
        try
        {
            if (draft.Docs.NeedsOverlay) h.Overlay = draft.Docs.Overlay();
            foreach (var chunk in BMChunks(draft.Docs.Rows()))
            {
                ApplyBM25(table, h, chunk, draft.Base);
                if (h.Overlay != null)
                {
                    foreach (var (k, v) in h.Changes) h.Overlay.Put(k, v);
                    h.Changes.Clear();
                }
            }
            return h;
        }
        catch { h.Dispose(); throw; }
    }

    private bool ApplyBM25(string table, BMStore.Head h, IEnumerable<BMStore.Entry> changes, BMStore.Head original)
    {
        ulong revision = checked(original.Revision + 1);
        bool wake = false, hadQueue = h.Pending != 0;
        var sizes = new Dictionary<long, byte[]>();
        var blocks = new Dictionary<(string Word, long Bucket), Block>();
        var counts = new Dictionary<string, ulong>();
        var masks = new SortedDictionary<byte[], UInt128>(new BMKeyComparer());
        var values = new List<(byte[] Key, byte[] Value)>();
        bool empty = h.Count == 0;
        foreach (var row in changes)
        {
            long id = row.Id;
            if (hadQueue || row.Data[0] == BMLater)
            {
                var queued = BMStore.Suffix([BMStore.Queued], (ulong)id);
                bool existed = row.Data[0] == BMConsume ||
                    (hadQueue && BMStore.Latest(this, table, queued, h) != null);
                if (row.Data[0] == BMLater)
                {
                    if (!existed) h.Pending = checked(h.Pending + 1);
                    values.Add((queued, row.Data));
                    wake = true;
                    continue;
                }
                // Cancel stale work even for a missing ID or identical replacement.
                if (existed)
                {
                    h.Pending = checked(h.Pending - 1);
                    values.Add((queued, []));
                }
            }
            var next = row.Data.Length == 1 ? null : BMStore.Decode<BM25Document>(row.Data.AsSpan(1));
            byte[] key = BMStore.Suffix([BMStore.Doc], (ulong)id);
            var prior = original.Count == 0 || empty ? null : BMStore.Latest(this, table, key, h);
            var before = prior?.Document();
            if (before == null && next == null) continue;
            var raw = row.Data.AsSpan(1);
            if (before != null && next != null && JsonNode.DeepEquals(JsonNode.Parse(prior.Data.AsSpan(8)), JsonNode.Parse(raw))) continue;
            var removed = BMStore.Facets(before);
            var changed = BMStore.Facets(next);
            changed.SymmetricExceptWith(removed);
            UInt128 bit = UInt128.One << (int)(id % 128);
            foreach (var k in changed)
            {
                if (!masks.TryGetValue(k, out var mask) && !empty) mask = BMStore.Mask(this, table, k, h);
                Require(((mask & bit) != 0) == removed.Contains(k), Corrupt);
                masks[k] = mask ^ bit;
            }
            bool wasVector = before?.Vector != null, isVector = next?.Vector != null;
            ulong oldRevision = prior?.Revision ?? 0;
            ulong vectorRevision = wasVector == isVector && (!isVector || before.Vector.AsSpan().SequenceEqual(next.Vector)) ? oldRevision : revision;
            h.Vectors = checked(h.Vectors - (wasVector ? 1UL : 0) + (isVector ? 1UL : 0));
            if (h.Graph != null)
            {
                bool was = wasVector && oldRevision > h.Indexed, now = isVector && vectorRevision > h.Indexed;
                if (was != now)
                {
                    h.Delta = checked(now ? h.Delta + 1 : h.Delta - 1);
                    values.Add((BMStore.Suffix([BMStore.Delta], (ulong)id), now ? new byte[] { 1 } : []));
                }
            }
            long group = id / BMStore.Width;
            if (!sizes.TryGetValue(group, out var lens)) sizes.Add(group, lens = BMStore.Lengths(this, table, h, group));
            BMStore.SetLengths(lens, h.Schema, id, next);
            h.Count = checked(h.Count - (before == null ? 0UL : 1UL) + (next == null ? 0UL : 1UL));
            for (int i = 0; i < h.Lengths.Length; i++)
            {
                var f = h.Schema.Fields[i].Name;
                h.Lengths[i] = checked(h.Lengths[i] - (ulong)(before?.Fields.GetValueOrDefault(f)?.Length ?? 0)
                    + (ulong)(next?.Fields.GetValueOrDefault(f)?.Length ?? 0));
            }
            var old = BMStore.Frequencies(h, before);
            var fresh = BMStore.Frequencies(h, next);
            foreach (string word in old.Keys.Union(fresh.Keys))
            {
                var a = old.GetValueOrDefault(word);
                var b = fresh.GetValueOrDefault(word);
                if (a.AsSpan().SequenceEqual(b)) continue;
                long bucket = id / BMStore.Width;
                if (!blocks.TryGetValue((word, bucket), out var block))
                {
                    byte[] k = BMStore.Suffix(BMStore.Term(BMStore.Post, word), (ulong)bucket);
                    block = empty ? new Block() : BMStore.Unpack(BMStore.Latest(this, table, k, h), h.Lengths.Length);
                    blocks.Add((word, bucket), block);
                }
                Require(a.AsSpan().SequenceEqual(block.GetValueOrDefault(id)), Corrupt);
                if (a == null || b == null)
                {
                    if (!counts.TryGetValue(word, out var n) && !empty) n = BMStore.Frequency(this, table, word, h);
                    counts[word] = checked(a == null ? n + 1 : n - 1);
                }
                if (b == null) block.Remove(id); else block[id] = b;
            }
            values.Add((key, next == null ? [] : [.. BMStore.Suffix([], vectorRevision), .. raw]));
        }
        if (values.Count == 0) return false;
        foreach (var (key, mask) in masks)
        {
            byte[] data = mask == 0 ? [] : new byte[16];
            if (mask != 0) WriteUInt128LittleEndian(data, mask);
            values.Add((key, data));
        }
        foreach (var (group, bytes) in sizes)
        {
            var key = BMStore.Suffix([BMStore.Length], (ulong)group);
            byte[] data = bytes.AsSpan().IndexOfAnyExcept((byte)0) < 0 ? [] : bytes;
            var old = BMStore.Latest(this, table, key, h);
            if (!data.AsSpan().SequenceEqual(old?.Data)) values.Add((key, data));
        }
        foreach (var (k, v) in values) h.Changes[k] = v;
        foreach (var (k, block) in blocks)
        {
            byte[] prefix = BMStore.Suffix(BMStore.Term(BMStore.Post, k.Word), (ulong)k.Bucket);
            h.Changes[prefix] = BMStore.Pack(block, h.Lengths.Length);
        }
        foreach (var (word, n) in counts)
            h.Changes[BMStore.Term(BMStore.Df, word)] = BMStore.FrequencyBytes(n);
        h.Revision = revision;
        return wake;
    }

    /// <summary>Read document count, total field lengths and document frequencies.</summary>
    public BM25Stats TextBM25Stats(string tableName)
    {
        using var h = BMStore.Read(this, tableName);
        var counts = new SortedDictionary<string, ulong>(StringComparer.Ordinal);
        foreach (var r in BMStore.Records(this, tableName, [BMStore.Df], h))
        {
            Require(r.Key.Length >= 4 && r.Data.Length == 8 && ReadUInt16BigEndian(r.Key.AsSpan(1)) == r.Key.Length - 3, Corrupt);
            counts.Add(Utf8.GetString(r.Key, 3, r.Key.Length - 3), ReadUInt64BigEndian(r.Data));
        }
        return new BM25Stats(h.Revision, h.Count, h.Lengths, counts);
    }
}
