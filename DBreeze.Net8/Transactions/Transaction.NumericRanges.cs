using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using DBreeze.DataTypes;
using DBreeze.LianaTrie;
using DBreeze.Tries;

namespace DBreeze.Transactions;

public partial class Transaction
{
    // Reserve the writer before looking for a different representation.
    // Read our own pending edits, even if a committed snapshot is also open.
    internal bool InsertDecimalIfAbsent(string tableName, decimal key, byte[] value)
    {
        LTrie table = NumericInsertTable(tableName);
        byte[] bytes = DataTypesConvertor.ConvertKey(key);
        if (ContainsDecimal(table, key, bytes)) return false;
        table.Add(ref bytes, ref value, out bool occupied, true);
        return !occupied;
    }

    // Called after the helper has checked the precision of the float/double key.
    internal bool InsertBinaryNumberIfAbsent(string tableName, byte[] bytes, byte[] value)
    {
        LTrie table = NumericInsertTable(tableName);
        table.Add(ref bytes, ref value, out bool occupied, true);
        return !occupied;
    }

    private LTrie NumericInsertTable(string tableName)
    {
        LTrie table = GetWriteTableFromBuffer(tableName);
        table.CheckTableCanBeModified();
        // Apply earlier operations in this table before testing for presence.
        // Checking just the requested bytes misses other decimal scales.
        if (_ownedSorter.HasPendingWrites(tableName))
            _ownedSorter.Flush(tableName);
        return table;
    }

    private bool ContainsDecimal(LTrie table, decimal key, byte[] bytes)
    {
        var root = table.rn;
        var prefixes = new LTrieRootNode.RootChildren(root, false);
        // The serialized digit count is zero exactly for signed or scaled zero.
        if ((bytes[14] & 31) == 0)
        {
            for (int rank = 0; rank >= -28; rank--)
                for (int sign = 0; sign < 2; sign++)
                    if (prefixes.ContainsKid(DecimalBound.Header(rank, sign != 0)) &&
                        root.GetKey(DecimalBound.Zero(rank, sign != 0), false, true).Exists)
                        return true;
            return false;
        }

        // All scales in one rank share 13 bytes and the top five bits
        // of the next byte. Only the remaining eleven bits are metadata.
        if (prefixes.ContainsKid(bytes[0]) &&
            HasDecimalPrefix(table, bytes))
            return true;

        // The historical Log10 can overcount the digits by one. Only
        // adjacent ranks can contain another encoding of this number.
        bool negative = bytes[0] < 128;
        int own = ((negative ? ~bytes[0] : bytes[0]) & 63) - 29;
        for (int rank = own - 1; rank <= own + 1; rank += 2)
        {
            if (rank < -28 || rank > 29 || !prefixes.ContainsKid(DecimalBound.Header(rank, negative)))
                continue;
            // Only unpack the coefficient when there are rows at this rank.
            var bound = new DecimalBound(key);
            UInt128 n = bound.Cut(rank, false);
            if (n < DecimalBound.Smallest || n >= DecimalBound.Smallest * 100 || n == bound.Cut(rank, true))
                continue;
            if (HasDecimalPrefix(table, DecimalBound.Key(rank, n, negative, false))) return true;
        }
        return false;
    }

    private bool HasDecimalPrefix(LTrie table, byte[] probe)
    {
        // A point lookup settles absent paths and compressed leaves.
        // Multiple scales on one branch require an actual row: an empty
        // branch can still be present immediately after a removal.
        bool? found = table.rn.MatchWriterPrefix(probe, 13, 0xF8);
        if (found.HasValue) return found.Value;

        byte[] end = (byte[])probe.Clone();
        end[13] |= 7;
        end[14] = 255;
        byte[] start = (byte[])probe.Clone();
        start[13] &= 0xF8;
        start[14] = 0;
        using var rows = table.IterateForwardFromTo(start, end, true, true, null, true).GetEnumerator();
        return rows.MoveNext();
    }

    // Called by the NumericRanges helper. A byte-ordered scan keeps its
    // published contract. All parts of one numeric scan share one read root.
    internal IEnumerable<Row<TKey, TValue>> ReadNumericRange<TKey, TValue>(string tableName,
        TKey start, bool includeStart, TKey stop, bool includeStop, bool reverse, bool scope)
        where TKey : struct, IComparable<TKey>
    {
        bool isDecimal = typeof(TKey) == typeof(decimal);
        if (!isDecimal && typeof(TKey) != typeof(float) && typeof(TKey) != typeof(double))
            throw new NotSupportedException("Expected a decimal, float or double key.");

        if (reverse)
        {
            (start, stop) = (stop, start);
            (includeStart, includeStop) = (includeStop, includeStart);
        }

        // Encode first to retain the built-in rejection of NaN and infinity.
        byte[] lo = isDecimal ? null : DataTypesConvertor.ConvertKey(start);
        int order = start.CompareTo(stop);
        byte[] hi = isDecimal || order == 0 ? lo : DataTypesConvertor.ConvertKey(stop);
        if (order > 0 || (order == 0 && !(includeStart && includeStop))) yield break;

        // A point or an interval rounded to one physical key needs one lookup.
        // Equal bytes do not imply equal numbers. Compare the decoded key to
        // both original bounds, even if they map to the same stored bytes.
        if (!isDecimal && (order == 0 || lo.AsSpan().SequenceEqual(hi)))
        {
            var point = ReadNumericPoint<TKey, TValue>(tableName, lo, scope);
            if (point != null)
            {
                int lower = point.Key.CompareTo(start);
                int upper = order == 0 ? lower : point.Key.CompareTo(stop);
                if ((lower > 0 || lower == 0 && includeStart) && (upper < 0 || upper == 0 && includeStop))
                    yield return point;
            }
            yield break;
        }

        LTrie table = GetReadTableFromBuffer(tableName, out var root, scope);
        if (table == null) yield break;
        var view = new NumericView<TKey, TValue>(table, root, _valuesLazyLoadingIsOn, reverse, ReadLifetime);
        if (isDecimal)
        {
            // Equal bounds reach here only if both endpoints are included.
            decimal low = (decimal)(object)start;
            var rows = order == 0 && low == 0
                ? view.DecimalZeros()
                : view.Decimals(low, includeStart, (decimal)(object)stop, includeStop);
            foreach (var row in rows)
                yield return row;
            yield break;
        }

        // A floating-point zero is stored between the positive fractions
        // and 1. Visit it separately, keeping both other runs in index order.
        int left = start.CompareTo(default), right = stop.CompareTo(default);
        bool hasZero = (left < 0 || left == 0 && includeStart) && (right > 0 || right == 0 && includeStop);
        for (int pass = -1; pass <= 1; pass++)
        {
            int side = reverse ? -pass : pass;
            if (side == 0)
            {
                if (hasZero)
                {
                    byte[] zero = DataTypesConvertor.ConvertKey(default(TKey));
                    var raw = table.GetKey(ref zero, root, view.Lazy);
                    if (raw.Exists) yield return view.Wrap(raw);
                }
                continue;
            }

            if (side < 0 ? left >= 0 : right <= 0) continue;
            byte[] from = lo, to = hi;
            if (side < 0 && right >= 0)
            {
                to = new byte[lo.Length];
                Array.Fill(to, (byte)255);
                to[0] = 127;
            }
            if (side > 0 && left <= 0)
            {
                from = new byte[lo.Length];
                from[0] = 128;
            }
            // Rounded endpoint keys can fall on either side of the user's
            // actual bounds. Compare decoded numbers, not rounded arguments.
            foreach (var raw in view.Scan(from, to))
            {
                if (raw.Key.Length != lo.Length) throw new InvalidDataException("Unexpected numeric key length.");
                var row = view.Wrap(raw);
                var key = row.Key;
                if (key.CompareTo(default) == 0) continue;
                int a = key.CompareTo(start), b = key.CompareTo(stop);
                if ((a > 0 || a == 0 && includeStart) && (b < 0 || b == 0 && includeStop))
                    yield return row;
            }
        }
    }

    // Same root and deferred-value semantics as Select, using the bytes
    // already encoded for the bounds. A clean writer retains its write view.
    private Row<TKey, TValue> ReadNumericPoint<TKey, TValue>(string tableName, byte[] key, bool scope)
    {
        LTrie table = GetReadTableFromBuffer(tableName, out var root, scope, pointLookup: true, out bool writerPoint);
        if (table == null) return null;
        var raw = writerPoint
            ? table.GetWriterKeyFromReadRoot(key, (LTrieRootNode)root, _valuesLazyLoadingIsOn)
            : table.GetKey(ref key, root, _valuesLazyLoadingIsOn);
        return raw.Exists ? new Row<TKey, TValue>(raw, null, root != null && !writerPoint, ReadLifetime) : null;
    }

    private readonly struct NumericView<TKey, TValue>
    {
        private readonly LTrie table;
        private readonly ITrieRootNode root;
        private readonly bool reverse;
        private readonly TransactionReadLifetime lifetime;
        internal readonly bool Lazy;

        internal NumericView(LTrie table, ITrieRootNode root, bool lazy, bool reverse, TransactionReadLifetime lifetime)
        {
            this.table = table;
            this.root = root;
            Lazy = lazy;
            this.reverse = reverse;
            this.lifetime = lifetime;
        }

        internal Row<TKey, TValue> Wrap(LTrieRow raw) => new(raw, null, root != null, lifetime);
        internal IEnumerable<LTrieRow> Scan(byte[] low, byte[] high) => reverse
            ? table.IterateBackwardFromTo(high, low, true, true, root, Lazy)
            : table.IterateForwardFromTo(low, high, true, true, root, Lazy);

        // Within a single sign and stored exponent, byte order is numeric
        // order. Across exponents, Log10 rounding can move a coefficient to
        // the adjacent bucket. Merge the ordered streams, keeping one row per
        // occupied bucket. A tie uses stored byte order in either direction.
        internal IEnumerable<Row<TKey, TValue>> Decimals(decimal low, bool incLow, decimal high, bool incHigh)
        {
            // One nonzero value usually occupies one rank, even with multiple
            // scales. Only merge if a second rank actually yields a row.
            var queue = low == high ? null : new PriorityQueue<(IEnumerator<LTrieRow> Cursor, Row<TKey, TValue> Row), (decimal, int)>();
            IEnumerator<LTrieRow> single = null;
            // Each active cursor is in the queue, in single or held here.
            // Keep it here through MoveNext and row decoding in case either throws.
            IEnumerator<LTrieRow> current = null;
            var lower = new DecimalBound(low);
            var upper = new DecimalBound(high);
            bool allowZero = (low < 0 || low == 0 && incLow) && (high > 0 || high == 0 && incHigh);
            // Up to 58 encodings of zero can be interleaved with nonzero
            // values. Check the first byte once for this enumeration only.
            // An exact decimal can have several encodings. Skip absent
            // ranks and reuse the committed path for the remaining suffix.
            bool point = low == high && root != null;
            bool filterPrefixes = point || low <= 0 && high >= 0;
            var prefixes = filterPrefixes ? table.ReadRootChildren(root) : default;
            try
            {
                for (int sign = 0; sign < 2; sign++)
                {
                    bool negative = sign == 0;
                    if ((negative ? low >= 0 : high <= 0) && !allowZero) continue;
                    bool fromZero = negative ? high >= 0 : low <= 0;
                    var first = negative ? upper : lower;
                    var last = negative ? lower : upper;
                    bool incFirst = negative ? incHigh : incLow;
                    bool incLast = negative ? incLow : incHigh;
                    for (int rank = -28; rank <= 29; rank++)
                    {
                        if (filterPrefixes && !prefixes.ContainsKid(DecimalBound.Header(rank, negative)))
                            continue;
                        bool zero = allowZero && rank <= 0;
                        UInt128 min = fromZero ? 0 : first.Cut(rank, !incFirst);
                        UInt128 end = (negative ? low >= 0 : high <= 0) ? 1 : last.Cut(rank, incLast);
                        // As rank grows the exclusive upper cut only decreases.
                        // Once below the first nonzero key, only signed zeros
                        // can remain, and those have rank <= 0.
                        if (!zero && end <= DecimalBound.Smallest) break;
                        if (!zero && min < DecimalBound.Smallest) min = DecimalBound.Smallest;
                        if (min >= end) continue;
                        // A signed zero has one exact key per scale. If this
                        // bucket cannot contain other values, avoid a range cursor.
                        if (zero && end <= DecimalBound.Smallest)
                        {
                            byte[] key = DecimalBound.Zero(rank, negative);
                            var raw = table.GetKey(ref key, root, Lazy);
                            if (raw.Exists) Enqueue(queue, null, raw);
                            continue;
                        }
                        byte[] a = DecimalBound.Key(rank, negative ? end - 1 : min, negative, false);
                        byte[] b = DecimalBound.Key(rank, negative ? min : end - 1, negative, true);
                        var matches = point && root is LTrieRootNode snapshot
                            ? snapshot.ReadCommittedSuffixRange(a, b, Lazy, reverse)
                            : null;
                        current = (matches ?? Scan(a, b)).GetEnumerator();
                        if (!current.MoveNext()) current.Dispose();
                        else if (queue == null && single == null) single = current;
                        else
                        {
                            if (single != null)
                            {
                                queue = new();
                                Enqueue(queue, single, single.Current);
                                single = null;
                            }
                            Enqueue(queue, current, current.Current);
                        }
                        current = null;
                    }
                }
                if (queue == null)
                {
                    if (single == null) yield break;
                    do { yield return DecimalRow(single.Current); } while (single.MoveNext());
                    yield break;
                }
                while (queue.TryDequeue(out var item, out _))
                {
                    current = item.Cursor;
                    yield return item.Row;
                    if (current == null) continue;
                    if (queue.Count == 0)
                    {
                        // All other streams are exhausted. The remaining
                        // records already have the requested order, ties included.
                        while (current.MoveNext()) yield return DecimalRow(current.Current);
                        yield break;
                    }
                    if (current.MoveNext()) Enqueue(queue, current, current.Current);
                    else current.Dispose();
                    current = null;
                }
            }
            finally
            {
                current?.Dispose();
                single?.Dispose();
                if (queue != null && queue.Count != 0)
                    foreach (var entry in queue.UnorderedItems) entry.Element.Cursor?.Dispose();
            }
        }

        // All zero encodings compare equal. Their byte order is negative
        // scales 0..28 then positive scales 28..0. Keep the original eager
        // collection of row links before yielding, without a merge heap.
        internal List<Row<TKey, TValue>> DecimalZeros()
        {
            var prefixes = table.ReadRootChildren(root);
            var rows = new List<Row<TKey, TValue>>();
            for (int pass = 0; pass < 2; pass++)
            {
                bool negative = reverse ? pass == 1 : pass == 0;
                for (int scale = 0; scale <= 28; scale++)
                {
                    int rank = pass == 0 ? -scale : scale - 28;
                    if (!prefixes.ContainsKid(DecimalBound.Header(rank, negative))) continue;
                    // A nonzero fraction can have the same header.
                    byte[] key = DecimalBound.Zero(rank, negative);
                    var raw = table.GetKey(ref key, root, Lazy);
                    if (raw.Exists) rows.Add(Wrap(raw));
                }
            }
            return rows;
        }

        private Row<TKey, TValue> DecimalRow(LTrieRow raw)
        {
            if (raw.Key.Length != 15) throw new InvalidDataException("Unexpected decimal key length.");
            return Wrap(raw);
        }

        private void Enqueue(PriorityQueue<(IEnumerator<LTrieRow>, Row<TKey, TValue>), (decimal, int)> queue,
            IEnumerator<LTrieRow> cursor, LTrieRow raw)
        {
            var row = DecimalRow(raw);
            decimal n = (decimal)(object)row.Key;
            queue.Enqueue((cursor, row), reverse ? (-n, -raw.Key[0]) : (n, raw.Key[0]));
        }
    }

    private readonly struct DecimalBound
    {
        private readonly UInt128 coefficient;
        private readonly int scale;
        private static readonly UInt128[] Powers = CreatePowers();
        // 28-digit normalized coefficient plus one digit. Log10 can
        // overcount digits by one at a power of ten, so allow 28 digits.
        internal static readonly UInt128 Smallest = Powers[27];
        private static readonly UInt128 Limit = (UInt128)10 << 96;
        private static readonly UInt128[] MaxCoefficients = CreateMaxCoefficients();

        // For each shift, cache the largest coefficient that can be scaled
        // without clipping. Both bounds share this table for every query.
        private static UInt128[] CreateMaxCoefficients()
        {
            var max = new UInt128[30];
            for (int i = 0; i < max.Length; i++) max[i] = (Limit - 1) / Powers[i];
            return max;
        }

        internal DecimalBound(decimal value)
        {
            Span<int> parts = stackalloc int[4];
            decimal.GetBits(value, parts);
            coefficient = ((UInt128)(uint)parts[2] << 64) | ((ulong)(uint)parts[1] << 32) | (uint)parts[0];
            scale = value.Scale;
        }

        private static UInt128[] CreatePowers()
        {
            var powers = new UInt128[31];
            powers[0] = 1;
            for (int i = 1; i < powers.Length; i++) powers[i] = powers[i - 1] * 10;
            return powers;
        }

        // abs(value) = (10 * storedCoefficient + lastDigit) * 10^(rank-29).
        // Return the first integer >= the bound, or > it for a strict cut.
        // Clipping before multiplication keeps the calculation inside UInt128.
        internal UInt128 Cut(int rank, bool strict)
        {
            int shift = 29 - rank - scale;
            if (coefficient == 0) return strict ? 1u : 0u;
            if (shift < 0)
                return (coefficient - (strict ? 0u : 1u)) / Powers[-shift] + 1;
            if (shift >= MaxCoefficients.Length || coefficient > MaxCoefficients[shift]) return Limit;
            return coefficient * Powers[shift] + (strict ? 1u : 0u);
        }

        internal static byte[] Zero(int rank, bool negative)
        {
            var key = Key(rank, 0, negative, false);
            int scale = -rank;
            key[13] |= (byte)(scale >> 3);
            key[14] = (byte)(scale << 5);
            return key;
        }

        internal static byte Header(int rank, bool negative) =>
            (byte)(((rank > 0 ? 192 : 128) | (29 + rank)) ^ (negative ? 255 : 0));

        internal static byte[] Key(int rank, UInt128 n, bool negative, bool upper)
        {
            int mask = negative ? -1 : 0;
            var key = new byte[15];
            key[0] = Header(rank, negative);
            UInt128 body = n / 10;
            BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(1), (uint)(body >> 64) ^ (uint)mask);
            BinaryPrimitives.WriteUInt64BigEndian(key.AsSpan(5), (ulong)body ^ (ulong)mask);
            // The final two bytes also hold scale/digit metadata. All
            // representations of the same endpoint must move together.
            key[13] = (byte)((((int)(n % 10) ^ mask) << 3) | (upper ? 7 : 0));
            key[14] = upper ? (byte)255 : (byte)0;
            return key;
        }
    }
}
