using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;

namespace DBreeze.TextSearch
{
    public partial class TextSearchTable
    {
        // Only a completed scan proves that external keys are ordered by
        // internal ID. Do not retain trees, rows or IDs after the table closes.
        private sealed class DocumentOrder
        {
            internal long Version;
            internal Prefix CheckedPrefix;
        }

        // Even when a caller stops at the first page, a strictly ordered
        // prefix proves where the next scan can start, never where it ends.
        private sealed record Prefix(long Version, bool Descending, int LastId);

        private static class OrderedTables
        {
            internal static readonly ConditionalWeakTable<LTrie, DocumentOrder> Versions = new();
        }

        // A byte-key interval is not necessarily contiguous in the document bitmap.
        // For small intervals use the external index and order only the matching IDs.
        // For a sparse query or a wider interval stream hits in insertion order.
        internal IEnumerable<byte[]> DocumentsInRange(List<byte[]> words, byte[] lower, byte[] upper, bool descending)
        {
            if (lower == null && upper?.Length == 0)
                lower = Array.Empty<byte>();
            if (lower != null && upper != null)
            {
                int order = lower.AsSpan().SequenceCompareTo(upper);
                if (order > 0)
                    yield break;
                if (order == 0)
                {
                    var row = ExternalIds().Select<byte[], int>(lower);
                    if (row.Exists && WABI.Matches(words, row.Value))
                        yield return row.Key;
                    yield break;
                }
            }

            var owner = i2e.CommittedOwner;
            long version = owner?.DtTableFixed ?? 0;
            if (owner != null && OrderedTables.Versions.TryGetValue(owner, out var proof) &&
                Volatile.Read(ref proof.Version) == version)
            {
                var ids = ExternalIds();
                int first = lower == null ? 1 : ids.Select<byte[], int>(lower).Value;
                int last = upper == null ? int.MaxValue : ids.Select<byte[], int>(upper).Value;
                if (first > 0 && last > 0 && version == i2e.CommittedOwner?.DtTableFixed)
                {
                    foreach (uint hit in WABI.TextSearch_AND_logic(words, descending ? last : first,
                        descending ? first : last, descending))
                    {
                        var row = i2e.Select<int, byte[]>((int)hit);
                        if (row.Exists)
                            yield return row.Value;
                    }
                    yield break;
                }
            }

            int budget = WABI.RangeProbeSize(words, out int hits);
            if (budget > 0 && lower?.Length != 0)
            {
                var matches = ProbeExternalRange(words, lower, upper, budget);
                if (matches != null)
                {
                    for (int i = 0; i < matches.Count; i++)
                        yield return matches[descending ? matches.Count - 1 - i : i].Key;
                    yield break;
                }
            }

            // A dense query already needs most documents. Check order while
            // streaming the mapping, without a second pass or retaining the IDs.
            if (owner != null && hits >= 128 && (ulong)hits * 2 >= i2e.Count())
            {
                foreach (var key in ScanDocuments(words, lower, upper, descending, owner, version))
                    yield return key;
                yield break;
            }

            foreach (uint hit in WABI.TextSearch_AND_logic(words, 0, 0, descending))
            {
                var row = i2e.Select<int, byte[]>((int)hit);
                if (!row.Exists)
                    continue;
                byte[] key = row.Value;
                if ((lower == null || key.AsSpan().SequenceCompareTo(lower) >= 0) &&
                    (upper == null || key.AsSpan().SequenceCompareTo(upper) <= 0))
                    yield return key;
            }
        }

        private List<(int Id, byte[] Key)> ProbeExternalRange(List<byte[]> words, byte[] lower, byte[] upper, int budget)
        {
            var ids = ExternalIds();
            if (budget > 64 && lower != null && upper != null)
            {
                // Use endpoint distance only to estimate cost. It cannot exclude a document.
                var first = ids.Select<byte[], int>(lower);
                var last = ids.Select<byte[], int>(upper);
                if (first.Exists && last.Exists && Math.Abs((long)first.Value - last.Value) >= budget)
                    return null;
            }

            var rows = lower == null
                ? ids.SelectBackwardStartFrom<byte[], int>(upper, true)
                : upper == null ? ids.SelectForwardStartFrom<byte[], int>(lower, true)
                : ids.SelectForwardFromTo<byte[], int>(lower, true, upper, true);
            var matches = new List<(int Id, byte[] Key)>();
            bool ordered = true;
            foreach (var row in rows)
            {
                if (--budget < 0)
                    return null;
                int id = row.Value;
                if (!WABI.Matches(words, id))
                    continue;
                if (matches.Count > 0 && matches[matches.Count - 1].Id > id)
                    ordered = false;
                matches.Add((id, row.Key));
            }
            if (!ordered)
                matches.Sort(static (a, b) => a.Id.CompareTo(b.Id));
            return matches;
        }

        private IEnumerable<byte[]> ScanDocuments(List<byte[]> words, byte[] lower, byte[] upper,
            bool descending, LTrie owner, long version)
        {
            var order = OrderedTables.Versions.GetValue(owner, static _ => new DocumentOrder());
            var prefix = Volatile.Read(ref order.CheckedPrefix);
            byte[] start = descending ? upper : lower;
            int resume = 0;
            if (start != null && prefix != null && prefix.Version == version && prefix.Descending == descending)
            {
                int id = ExternalIds().Select<byte[], int>(start).Value;
                if (id > 0 && (descending ? id >= prefix.LastId : id <= prefix.LastId) &&
                    version == i2e.CommittedOwner?.DtTableFixed)
                    resume = id;
            }

            var rows = descending
                ? resume > 0 ? i2e.SelectBackwardStartFrom<int, byte[]>(resume, true) : i2e.SelectBackward<int, byte[]>()
                : resume > 0 ? i2e.SelectForwardStartFrom<int, byte[]>(resume, true) : i2e.SelectForward<int, byte[]>();
            bool rememberStart = start != null && resume == 0;
            byte[] previous = null;
            int length = 0;
            bool ordered = true;
            foreach (var row in rows)
            {
                byte[] key = row.Value;
                if (ordered)
                {
                    if (previous != null)
                    {
                        int comparison = key.AsSpan().SequenceCompareTo(previous.AsSpan(0, length));
                        ordered = descending ? comparison < 0 : comparison > 0;
                    }
                    // A consumer may mutate a returned array before MoveNext.
                    if (previous == null || previous.Length < key.Length)
                        previous = new byte[Math.Max(16, key.Length)];
                    key.CopyTo(previous, 0);
                    length = key.Length;
                    if (rememberStart && ordered && key.AsSpan().SequenceEqual(start))
                    {
                        if (version == i2e.CommittedOwner?.DtTableFixed)
                            Volatile.Write(ref order.CheckedPrefix, new Prefix(version, descending, row.Key));
                        rememberStart = false;
                    }
                }
                if ((lower == null || key.AsSpan().SequenceCompareTo(lower) >= 0) &&
                    (upper == null || key.AsSpan().SequenceCompareTo(upper) <= 0) &&
                    WABI.Matches(words, row.Key))
                    yield return key;
            }
            if (ordered && version == i2e.CommittedOwner?.DtTableFixed)
                Volatile.Write(ref order.Version, version);
        }

        private NestedTable ExternalIds()
        {
            if (e2i == null)
            {
                e2i = _tran.SelectTable<byte>(_tableName, 1, 0);
                e2i.ValuesLazyLoadingIsOn = false;
            }
            return e2i;
        }
    }
}
