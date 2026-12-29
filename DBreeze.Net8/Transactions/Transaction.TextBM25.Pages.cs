using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using static System.Buffers.Binary.BinaryPrimitives;
using static DBreeze.TextBM25.BM25;

namespace DBreeze.Transactions;

public partial class Transaction
{
    private static partial class BMStore
    {
        // A link is a birth revision followed by DBreeze's 16-byte address.
        // Directory separators are inclusive upper bounds, in byte order.
        private const int MinPage = 4096, Start = 16;
        internal const int Classes = 19;
        private static ulong[] Link(byte[] bytes)
        {
            Require(bytes.Length == 24, Corrupt);
            return [ReadUInt64BigEndian(bytes), ReadUInt64BigEndian(bytes.AsSpan(8)),
                ReadUInt64BigEndian(bytes.AsSpan(16))];
        }
        private static byte[] Encode(ulong[] link)
        {
            var bytes = new byte[24];
            for (int i = 0; i < 3; i++) WriteUInt64BigEndian(bytes.AsSpan(i * 8), link[i]);
            return bytes;
        }
        private static int SizeClass(ulong[] link)
        {
            uint size = unchecked((uint)link[2]);
            Require(link[0] > 0 && link[1] >= 64 && size >= MinPage && size <= 1 << 30 &&
                BitOperations.IsPow2(size) && link[2] >> 32 == size, Corrupt);
            return BitOperations.Log2(size) - 12;
        }
        private static byte[] FreeKey(int c, ulong i) => Suffix([0x7f, (byte)c], i);
        private static (ulong[] Link, ulong Until) FreeEntry(Transaction tx, string table, int c, ulong index)
        {
            var data = tx.Select<byte[], byte[]>(table, FreeKey(c, index)).Value;
            Require(data?.Length == 32, Corrupt);
            var link = Link(data[..24]);
            ulong until = ReadUInt64BigEndian(data.AsSpan(24));
            Require(SizeClass(link) == c && (until == 0 || until > link[0]), Corrupt);
            return (link, until);
        }
        private static bool Available(ulong[] pins, ulong[] link, ulong until) =>
            until == 0 || !Array.Exists(pins, r => r >= link[0] && r < until);

        private sealed class Page
        {
            private readonly byte[] data;
            private readonly int end;
            private int pos = Start;
            internal Page(Transaction tx, string name, ulong[] link, int depth)
            {
                SizeClass(link);
                data = tx.SelectDataBlock(name, Encode(link)[8..]);
                Require(data is { Length: >= Start } && data.AsSpan(0, 4).SequenceEqual("BMPG"u8)
                    && ReadUInt64BigEndian(data.AsSpan(4)) == link[0], Corrupt);
                int marker = ReadInt32BigEndian(data.AsSpan(12));
                end = marker & int.MaxValue;
                Require((marker < 0) == (depth > 0) && end > Start && end <= data.Length, Corrupt);
            }
            internal Entry Next(byte[] lower)
            {
                while (pos < end)
                {
                    Require(end - pos >= 8, Corrupt);
                    int k = ReadInt32BigEndian(data.AsSpan(pos)), v = ReadInt32BigEndian(data.AsSpan(pos + 4));
                    pos += 8;
                    Require(k > 0 && v > 0 && k <= end - pos && v <= end - pos - k, Corrupt);
                    int at = pos;
                    pos += k + v;
                    if (data.AsSpan(at, k).SequenceCompareTo(lower) < 0) continue;
                    return new Entry(data[at..(at + k)], data[(at + k)..pos]);
                }
                return null;
            }
        }

        private static IEnumerable<Entry> Walk(Transaction tx, string table, ulong[] link, int depth, byte[] prefix)
        {
            if (link == null) yield break;
            var page = new Page(tx, table, link, depth);
            while (page.Next(prefix) is { } row)
            {
                bool match = row.Key.AsSpan().StartsWith(prefix);
                if (depth == 0)
                {
                    if (!match) yield break;
                    yield return row;
                }
                else
                {
                    foreach (var item in Walk(tx, table, Link(row.Data), depth - 1, prefix)) yield return item;
                    if (!match) yield break;
                }
            }
        }
        internal static Entry Latest(Transaction tx, string table, byte[] key, Head h)
        {
            if (h.Changes.TryGetValue(key, out var data) ||
                (h.Overlay != null && h.Overlay.Find(key, out data)))
                return data.Length == 0 ? null : new Entry(key, data);
            var link = h.Root;
            if (link == null) return null;
            for (int i = h.Depth; i >= 0; i--)
            {
                var row = new Page(tx, table, link, i).Next(key);
                if (row == null) return null;
                if (i == 0) return row.Key.AsSpan().SequenceEqual(key) ? row : null;
                link = Link(row.Data);
            }
            throw new System.IO.InvalidDataException(Corrupt);
        }

        internal static IEnumerable<Entry> Records(Transaction tx, string table, byte[] prefix, Head h)
        {
            var rows = Walk(tx, table, h.Root, h.Depth, prefix);
            if (h.Overlay == null && h.Changes.Count == 0)
            {
                foreach (var row in rows) yield return row;
                yield break;
            }
            using var disk = rows.GetEnumerator();
            bool more = disk.MoveNext();
            var edits = h.Overlay?.Prefix(prefix) ?? h.Changes
                .Where(e => e.Key.AsSpan().StartsWith(prefix)).Select(e => new Entry(e.Key, e.Value));
            foreach (var (k, v) in edits)
            {
                while (more && disk.Current.Key.AsSpan().SequenceCompareTo(k) < 0)
                {
                    yield return disk.Current;
                    more = disk.MoveNext();
                }
                if (more && disk.Current.Key.AsSpan().SequenceEqual(k)) more = disk.MoveNext();
                if (v.Length != 0) yield return new Entry(k, v);
            }
            while (more) { yield return disk.Current; more = disk.MoveNext(); }
        }

        internal sealed class PageWriter(Transaction tx, string table, Head h, ulong[] pins)
        {
            private readonly List<(ulong[] Link, ulong Until)> retired = new();
            private ulong[] Allocate(byte[] data)
            {
                int c = BitOperations.Log2((uint)data.Length) - 12;
                byte[] address = null;
                while (h.Free[c] > 0)
                {
                    var item = FreeEntry(tx, table, c, --h.Free[c]);
                    if (Available(pins, item.Link, item.Until))
                    {
                        address = Encode(item.Link)[8..];
                        break;
                    }
                    retired.Add(item);
                }
                var ptr = tx.InsertDataBlock(table, address, data);
                return [h.Revision, ReadUInt64BigEndian(ptr), ReadUInt64BigEndian(ptr.AsSpan(8))];
            }

            private Entry Flush(List<Entry> entries, int start, int stop, int used, bool branch)
            {
                Require(used <= 1 << 30);
                int capacity = checked((int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(MinPage, used)));
                byte[] data = new byte[capacity];
                "BMPG"u8.CopyTo(data);
                WriteUInt64BigEndian(data.AsSpan(4), h.Revision);
                WriteInt32BigEndian(data.AsSpan(12), branch ? used | int.MinValue : used);
                int pos = Start;
                for (int i = start; i < stop; i++)
                {
                    var row = entries[i];
                    WriteInt32BigEndian(data.AsSpan(pos), row.Key.Length);
                    WriteInt32BigEndian(data.AsSpan(pos + 4), row.Data.Length);
                    pos += 8;
                    row.Key.CopyTo(data, pos); pos += row.Key.Length;
                    row.Data.CopyTo(data, pos); pos += row.Data.Length;
                }
                return new Entry(entries[stop - 1].Key, Encode(Allocate(data)));
            }

            private List<Entry> Split(List<Entry> entries, bool branch)
            {
                var output = new List<Entry>();
                int start = 0, used = Start;
                for (int i = 0; i < entries.Count; i++)
                {
                    int n = checked(8 + entries[i].Key.Length + entries[i].Data.Length);
                    if (i - start >= (branch ? 2 : 1) && (long)used + n > MinPage)
                    {
                        output.Add(Flush(entries, start, i, used, branch));
                        start = i; used = Start;
                    }
                    used = checked(used + n);
                }
                if (start < entries.Count) output.Add(Flush(entries, start, entries.Count, used, branch));
                return output;
            }

            private List<Entry> Edit(ulong[] old, int depth,
                IEnumerator<KeyValuePair<byte[], byte[]>> changes, ref bool more, byte[] limit)
            {
                var entries = new List<Entry>();
                if (old != null)
                {
                    var page = new Page(tx, table, old, depth);
                    while (page.Next([]) is { } entry) entries.Add(entry);
                    retired.Add((old, old[0] == h.Revision ? 0UL : h.Revision));
                }
                if (depth == 0)
                {
                    // Both inputs are ordered. Keep only the next output page
                    // and its separators, including for a new empty tree.
                    var output = new List<Entry>();
                    var leaf = new List<Entry>();
                    int used = Start, index = 0;
                    while (true)
                    {
                        Entry row;
                        bool hasEdit = more && (limit == null || changes.Current.Key.AsSpan().SequenceCompareTo(limit) <= 0);
                        if (!hasEdit)
                        {
                            if (index == entries.Count) break;
                            row = entries[index++];
                        }
                        else
                        {
                            var (key, value) = changes.Current;
                            int order = index == entries.Count ? 1 : entries[index].Key.AsSpan().SequenceCompareTo(key);
                            if (order < 0) row = entries[index++];
                            else
                            {
                                if (order == 0) index++;
                                more = changes.MoveNext();
                                if (value.Length == 0) continue;
                                row = new Entry(key, value);
                            }
                        }
                        int n = checked(8 + row.Key.Length + row.Data.Length);
                        if (leaf.Count != 0 && (long)used + n > MinPage)
                        {
                            output.Add(Flush(leaf, 0, leaf.Count, used, false));
                            leaf.Clear();
                            used = Start;
                        }
                        used = checked(used + n);
                        leaf.Add(row);
                    }
                    if (leaf.Count != 0) output.Add(Flush(leaf, 0, leaf.Count, used, false));
                    return output;
                }
                var children = new List<Entry>();
                for (int i = 0; i < entries.Count; i++)
                {
                    var child = entries[i];
                    byte[] bound = i == entries.Count - 1 ? limit : child.Key;
                    if (more && (bound == null || changes.Current.Key.AsSpan().SequenceCompareTo(bound) <= 0))
                        children.AddRange(Edit(Link(child.Data), depth - 1, changes, ref more, bound));
                    else children.Add(child);
                }
                return Split(children, true);
            }

            internal void Publish()
            {
                if (h.Changes.Count == 0) return;
                using IEnumerator<KeyValuePair<byte[], byte[]>> changes = h.Changes.GetEnumerator();
                bool more = changes.MoveNext();
                var root = Edit(h.Root, h.Depth, changes, ref more, null);
                while (root.Count > 1)
                {
                    Require(++h.Depth <= 32, Corrupt);
                    root = Split(root, true);
                }
                h.Root = root.Count == 0 ? null : Link(root[0].Data);
                if (h.Root == null) h.Depth = 0;
                h.Changes.Clear();
                // Do not reuse pages retired by this commit while the old
                // published head can still be acquired by a new reader.
                foreach (var (v, until) in retired)
                {
                    int c = SizeClass(v);
                    tx.Insert(table, FreeKey(c, h.Free[c]++), Suffix(Encode(v), until));
                }
            }
        }
        // Validate the selected root only. The pool belongs to the writer
        // and can already refer to a later committed revision.
        internal static void VerifyPages(Transaction tx, string table, Head h)
        {
            using var seen = tx.NewBMRuns(tx.GetReadTableFromBuffer(table, out _));
            long visits = 0;
            byte[] last = [];
            void Visit(ulong[] link, int depth, ulong limit)
            {
                Require(link[0] <= limit, Corrupt);
                seen.Put(Suffix([], link[1]), []);
                visits++;
                var page = new Page(tx, table, link, depth);
                while (page.Next([]) is { } row)
                {
                    if (depth == 0)
                    {
                        Require(row.Key.AsSpan().SequenceCompareTo(last) > 0 && row.Key[0] is >= Doc and <= Queued, Corrupt);
                        last = row.Key;
                    }
                    else
                    {
                        Visit(Link(row.Data), depth - 1, link[0]);
                        Require(last.AsSpan().SequenceEqual(row.Key), Corrupt);
                    }
                }
            }
            if (h.Root != null) Visit(h.Root, h.Depth, h.Revision);
            // Equal offsets collapse across sorted runs.
            Require(seen.Rows().LongCount() == visits, Corrupt);
        }
        internal static int Compact(Transaction tx, string table, Head h, ulong[] pins)
        {
            int removed = 0;
            for (int c = 0; c < h.Free.Length; c++)
                for (ulong i = 0; i < h.Free[c]; i++)
                {
                    var (link, until) = FreeEntry(tx, table, c, i);
                    if (until != 0 && Available(pins, link, until))
                    {
                        tx.Insert(table, FreeKey(c, i), Suffix(Encode(link), 0));
                        removed++;
                    }
                }
            return removed;
        }
    }
}
