using DBreeze;
using DBreeze.Deployment;
using DBreeze.Transactions;
using DBreeze.Utils;

internal static class NumericRangeTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Numeric range assertion failed at line {line}");
    }

    private static readonly decimal tiny = new(1, 0, 0, false, 28);
    private static readonly decimal[] amounts = [
        decimal.MinValue, -10000000000000000m, -999999999999994m, -999999999999993.9m,
        -1.00m, -1m, -0.5m, -tiny, new decimal(0,0,0,true,28), new decimal(0,0,0,true,0),
        0m, 0.000m, tiny, 0.5m, 1m, 1.0m, 1.00m,
        999999999999993.9m, 999999999999994m, 10000000000000000m, decimal.MaxValue];
    private static readonly double[] doubles = [
        double.MinValue, -1, -0.5, -double.Epsilon, -0d, double.Epsilon, 0.5, 1,
        Math.BitIncrement(1d), Math.BitDecrement(1d), double.MaxValue];
    private static readonly float[] singles = [
        float.MinValue, -1, -0.5f, -float.Epsilon, -0f, float.Epsilon, 0.5f, 1,
        MathF.BitIncrement(1f), MathF.BitDecrement(1f), float.MaxValue];

    private static void Load<K>(Transaction tx, string name, K[] keys)
    {
        for (int i = 0; i < keys.Length; i++) tx.Insert(name, keys[i], i + 1);
    }

    private static void Ranges<K>(Transaction tx, string name, K[] keys) where K : struct, IComparable<K>
    {
        // Stable sort preserves byte order of equal values. Expected bounds
        // come from the caller, including arguments that do not round-trip.
        var rows = tx.SelectForward<K, int>(name).OrderBy(row => row.Key).ToArray();
        for (int i = 0; i < keys.Length; i++)
        {
            foreach (K high in new[] { keys[i], keys[Math.Min(i+2, keys.Length-1)], keys[^1] })
            for (int mode = 0; mode < 4; mode++)
            {
                K low = keys[i];
                bool a = (mode & 1) != 0, b = (mode & 2) != 0;
                var want = rows.Where(r => r.Key.CompareTo(low) >= (a ? 0 : 1)
                    && r.Key.CompareTo(high) <= (b ? 0 : -1)).Select(r => r.Value).ToArray();
                var f = tx.SelectNumericForwardFromTo<K, int>(name, low, a, high, b);
                var r = tx.SelectNumericBackwardFromTo<K, int>(name, high, b, low, a);
                if (!f.Select(row => row.Value).SequenceEqual(want) ||
                    !r.Select(row => row.Value).SequenceEqual(want.Reverse()))
                    throw new Exception($"{name} [{low}, {high}] {mode} expected {string.Join(",", want)}.");
            }
        }
        Check(!tx.SelectNumericForwardFromTo<K, int>(name, keys[^1], true, keys[0], true).Any());
    }

    private static void LazyWriter()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using var tx = db.GetTransaction();
        tx.ValuesLazyLoadingIsOn = true;
        // Reserve room, shrink, open lazy iterators, then grow in place
        // beyond the short read. First Value must re-read the header.
        byte[] large = Enumerable.Repeat((byte)42, 500).ToArray();
        tx.Insert("lazy", 0, large);
        tx.Insert("lazy", 0, new byte[] { 1 }, out byte[] smallAt);
        var f = tx.SelectForward<int, byte[]>("lazy").Single();
        var b = tx.SelectBackward<int, byte[]>("lazy").Single();
        // Four bytes of the original 500 now describe the reservation.
        byte[] fits = large[..496];
        tx.Insert("lazy", 0, fits, out byte[] grownAt);
        Check(smallAt.SequenceEqual(grownAt));
        Check(f.Value.SequenceEqual(fits) && b.Value.SequenceEqual(fits));
        var beforeMove = tx.SelectBackward<int, byte[]>("lazy").Single();
        tx.Insert("lazy", 0, large, out byte[] movedAt);
        Check(!grownAt.SequenceEqual(movedAt) && beforeMove.Value.SequenceEqual(fits));
        Check(tx.Select<int, byte[]>("lazy", 0).Value.SequenceEqual(large));

        for (int i = 1; i <= 1024; ++i) tx.Insert("lazy", i, i);
        tx.Commit();
        long Measure()
        {
            int count = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach (var row in tx.SelectForwardFromTo<int, int>("lazy", 1, true, 512, true))
                Check(row.Value == ++count);
            Check(count == 512);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Measure();
        // An eager 4 KiB probe per value alone exceeds this allowance.
        Check(Measure() < 512 * 2048);
    }

    internal static void Run(string root)
    {
        LazyWriter();
        using (var memory = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY }))
            DecimalPrefixes(memory);
        using (var disk = new DBreezeEngine(Path.Combine(root, Guid.NewGuid().ToString("N"))))
            DecimalPrefixes(disk);
        string dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        using (var db = new DBreezeEngine(dir))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("double", "prices", "single");
            Load(tx, "prices", amounts);
            Load(tx, "single", singles);
            Load(tx, "double", doubles);
            tx.Commit();
        }
        using (var db = new DBreezeEngine(dir))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("double", "prices");
            Ranges(tx, "prices", amounts);
            Ranges(tx, "single", singles);
            Ranges(tx, "double", doubles);
            Check(!tx.SelectNumericForwardFromTo<double, int>("missing", -1, true, 1, true).Any());
            Check(!db.Scheme.IfUserTableExists("missing"));
            // The original scan remains byte-ordered.
            Check(!tx.SelectForwardFromTo<double, int>("double", 0, true, 1, true).Any(r => r.Key == 0.5));
            tx.Insert("double", 0.25, 99);
            tx.Insert("prices", 0.25m, 99);
            foreach (bool lazy in new[] { false, true })
            {
                tx.ValuesLazyLoadingIsOn = lazy;
                foreach (bool scope in new[] { false, true })
                {
                    Check(tx.SelectNumericForwardFromTo<double, int>("double", 0, true, 1, true, scope)
                        .Any(r => r.Value == 99) == !scope);
                    Check(tx.SelectNumericBackwardFromTo<decimal, int>("prices", 1, true, 0, true, scope)
                        .Any(r => r.Value == 99) == !scope);
                }
            }
            tx.Rollback();
            Check(tx.SelectNumericForwardFromTo<decimal, int>("prices", 999999999999993.9m, true, 999999999999994m, true)
                .Select(r => r.Key).SequenceEqual(new[] {999999999999993.9m, 999999999999994m}));
            Check(!tx.SelectNumericForwardFromTo<double, int>("double", 0, true, 1, true).Any(r => r.Value == 99));
            Check(tx.SelectNumericForwardFromTo<decimal, int>("prices", decimal.MinValue, true, decimal.MaxValue, true).Take(1).Count()==1);
        }
    }

    private static void BinaryPoints<T>(DBreezeEngine db, string name, T one, T above, T below)
        where T : struct, IComparable<T>
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name);
        tx.Insert(name, one, 71);
        tx.Commit();

        // Both neighbours encode to the same bytes. Only the stored number
        // belongs to an exact numeric query, regardless of the scan direction.
        void Query(T low, bool incLow, T high, bool incHigh, bool scope, int? expected)
        {
            var f = tx.SelectNumericForwardFromTo<T, int>(name, low, incLow, high, incHigh, scope).SingleOrDefault();
            var b = tx.SelectNumericBackwardFromTo<T, int>(name, high, incHigh, low, incLow, scope).SingleOrDefault();
            if (!expected.HasValue) { Check(f == null && b == null); return; }
            Check(f.Key.CompareTo(one) == 0 && b.Key.CompareTo(one) == 0);
            Check(f.Value == expected && b.Value == expected);
            Check(f.CopyStoredNumericKey().SequenceEqual(b.CopyStoredNumericKey()));
            Check(f.LinkToValue.SequenceEqual(b.LinkToValue));
        }

        // The committed lookup may use a cached read root, but the writer's
        // lazy value still follows an in-place update made after the lookup.
        tx.ValuesLazyLoadingIsOn = true;
        var writer = tx.SelectNumericForwardFromTo<T, int>(name, one, true, one, true).Single();
        tx.Insert(name, one, 74);
        Check(writer.Value == 74);
        tx.Rollback();
        foreach (bool lazy in new[] { true, false })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            Check(tx.Select<T, int>(name, above).Value == 71);
            Check(tx.Select<T, int>(name, below).Value == 71);
            Query(above, true, above, true, false, null);
            Query(below, true, below, true, false, null);
            Query(below, false, above, false, false, 71);
            Query(one, false, above, true, false, null);
            Query(below, true, one, false, false, null);
            Query(one, true, one, true, true, 71);
            tx.Insert(name, one, 83);
            Query(one, true, one, true, false, 83);
            Query(one, true, one, true, true, 71);
            tx.RemoveKey(name, one);
            Query(one, true, one, true, false, null);
            Query(one, true, one, true, true, 71);
            tx.Rollback();
            Query(one, true, one, true, false, 71);
        }
    }

    private static void DecimalPrefixes(DBreezeEngine db)
    {
        BinaryPoints(db, "point-single", 1.5f, MathF.BitIncrement(1.5f), MathF.BitDecrement(1.5f));
        BinaryPoints(db, "point-double", 1.5d, Math.BitIncrement(1.5d), Math.BitDecrement(1.5d));
        BinaryPoints(db, "point-negative", -1.5d, Math.BitIncrement(-1.5d), Math.BitDecrement(-1.5d));
        StoredNumericKeys(db);
        DecimalPoints(db);
        DecimalTail(db);
        ExactZeros(db);
        const string name = "prefixes";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name);
        tx.Insert(name, -tiny, 1);
        tx.Insert(name, 1m, 2);
        tx.Commit();

        int[] Scan(bool committed) => tx.SelectNumericForwardFromTo<decimal, int>(
            name, -1m, true, 1m, true, committed).Select(r => r.Value).ToArray();

        // Create and remove whole first-byte branches before the first read.
        tx.RemoveKey(name, -tiny);
        tx.Insert(name, 0.00001m, 3);
        tx.Insert(name, 1.00m, 4);
        Check(Scan(false).SequenceEqual(new[] { 3, 2, 4 }));
        Check(Scan(true).SequenceEqual(new[] { 1, 2 }));
        tx.Rollback();
        Check(Scan(false).SequenceEqual(new[] { 1, 2 }));

        // Different zero signs and scales occupy all 58 zero prefixes.
        for (byte scale = 0; scale <= 28; scale++)
        {
            tx.Insert(name, new decimal(0, 0, 0, false, scale), 10 + scale);
            tx.Insert(name, new decimal(0, 0, 0, true, scale), 40 + scale);
        }
        tx.Commit();
        int[] zeros = tx.SelectForward<decimal, int>(name)
            .Where(r => r.Key == 0).Select(r => r.Value).ToArray();
        Check(zeros.Length == 58);
        Check(tx.SelectNumericForwardFromTo<decimal, int>(name, 0, true, 0, true)
            .Select(r => r.Value).SequenceEqual(zeros));
        Check(tx.SelectNumericBackwardFromTo<decimal, int>(name, 0, true, 0, true)
            .Select(r => r.Value).SequenceEqual(zeros.Reverse()));
        Check(tx.SelectNumericBackwardFromTo<decimal, int>(name, 0, false, -1, true)
            .Single().Value == 1);
        tx.RemoveAllKeys(name, false);
        Check(Scan(false).Length == 0);
        Check(Scan(true).Length == 60);
        tx.Rollback();
        Check(Scan(false).Length == 60);
    }

    private static void ExactZeros(DBreezeEngine db)
    {
        const string name = "exact-zero";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name);
        tx.Insert(name, -0.5m, 1);
        tx.Insert(name, 0.5m, 2);
        tx.Commit();

        int[] Read(bool scope, bool reverse)
        {
            var rows = reverse
                ? tx.SelectNumericBackwardFromTo<decimal, int>(name, 0m, true, 0m, true, scope)
                : tx.SelectNumericForwardFromTo<decimal, int>(name, 0m, true, 0m, true, scope);
            return rows.Select(row =>
            {
                Check(row.Key == 0);
                if (!scope) Check(tx.SelectDirect<decimal, int>(name, row.LinkToValue).Value == row.Value);
                return row.Value;
            }).ToArray();
        }

        // Both fraction headers also occur in zero keys.
        Check(Read(false, false).Length == 0 && Read(true, true).Length == 0);
        foreach (bool lazy in new[] { false, true })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            tx.Insert(name, new decimal(0, 0, 0, true, 0), 3);
            tx.Insert(name, new decimal(0, 0, 0, true, 28), 4);
            tx.Insert(name, 0.000m, 5);
            tx.Insert(name, 0m, 6);
            Check(Read(false, false).SequenceEqual(new[] { 3, 4, 5, 6 }));
            Check(Read(false, true).SequenceEqual(new[] { 6, 5, 4, 3 }));
            Check(Read(true, false).Length == 0);
            Check(!tx.SelectNumericForwardFromTo<decimal, int>(name, 0m, false, 0m, true).Any());
            Check(!tx.SelectNumericBackwardFromTo<decimal, int>(name, 0m, true, 0m, false).Any());
            tx.Rollback();
            Check(Read(false, true).Length == 0);
        }
        tx.Insert(name, 0m, 7);
        tx.Commit();
        Check(Read(true, true).Single() == 7);
        tx.RemoveKey(name, 0m);
        Check(Read(false, false).Length == 0 && Read(true, false).Single() == 7);
        tx.Rollback();
        Check(Read(false, false).Single() == 7);
    }

    private static void DecimalTail(DBreezeEngine db)
    {
        const string name = "decimal-tail", mixed = "decimal-length";
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name, mixed);
        tx.Insert(name, -5m, -1);
        tx.Insert(name, 0m, 0);
        tx.Insert(name, 0.05m, 1);
        for (int i = 0; i <= 64; i++) tx.Insert(name, (2048 + i) / 4096m, i + 2);
        tx.Insert(name, 0.50m, 67);
        tx.Insert(name, 0.5000m, 68);
        tx.Commit();

        foreach (bool lazy in new[] { false, true })
        foreach (bool scope in new[] { false, true })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            var expected = tx.SelectForward<decimal, int>(name).OrderBy(r => r.Key)
                .Select(r => r.Value).ToArray();
            Check(expected.Length == 70);
            var all = tx.SelectNumericForwardFromTo<decimal, int>(name, -5m, true, 1m, false, scope);
            Check(all.Take(1).Single().Value == expected[0]);
            Check(all.Take(9).Select(r => r.Value).SequenceEqual(expected.Take(9)));
            Check(all.Select(r => r.Value).SequenceEqual(expected));
            var tail = tx.SelectNumericBackwardFromTo<decimal, int>(name, 1m, false, 0.5m, true, scope);
            Check(tail.Select(r => r.Value).SequenceEqual(expected.Skip(3).Reverse()));
        }

        // A key with a suffix inside the last stream must still be rejected
        // on MoveNext, even if the caller only wants values.
        tx.Insert(mixed, 0.5m, 1);
        tx.Insert(mixed, 0.6m.To_15_bytes_array_BigEndian().Append((byte)1).ToArray(), 2);
        using var it = tx.SelectNumericForwardFromTo<decimal, int>(mixed, 0.5m, true, 0.7m, true).GetEnumerator();
        Check(it.MoveNext() && it.Current.Value == 1);
        try { it.MoveNext(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected a decimal key length error.");
    }

    private static void DecimalPoints(DBreezeEngine db)
    {
        const string name = "decimal-points";
        using (var seed = db.GetTransaction())
        {
            seed.Insert(name, 100.00m, 1);
            seed.Insert(name, 101.00m, 2);
            seed.Insert(name, -100.00m, 3);
            seed.Insert(name, -100m, 4);
            seed.Insert(name, 1.00m, 5);
            // Exercise every possible scale of one number across both suffix bytes.
            for (int scale = 0; scale <= 28; scale++)
            {
                var key = decimal.Parse("3." + new string('0', scale), System.Globalization.CultureInfo.InvariantCulture);
                seed.Insert(name, key, 100 + scale);
            }
            seed.Commit();
        }
        using var tx = db.GetTransaction();
        Check(tx.Count(name) == 34);
        foreach (bool lazy in new[] { false, true })
        foreach (bool reverse in new[] { false, true })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            foreach (decimal value in new[] { 100m, -100.0m, 100.001m, 101m, 1m, 2m, 3m })
            {
                var physical = tx.SelectForward<decimal, int>(name).Where(r => r.Key == value);
                var expected = (reverse ? physical.Reverse() : physical).ToArray();
                var query = reverse
                    ? tx.SelectNumericBackwardFromTo<decimal, int>(name, value, true, value, true)
                    : tx.SelectNumericForwardFromTo<decimal, int>(name, value, true, value, true);
                if (expected.Length != 0) Check(query.First().Value == expected[0].Value);
                var result = query.ToArray();
                Check(result.Length == expected.Length);
                for (int i = 0; i < result.Length; i++)
                {
                    Check(result[i].Key == value && result[i].Value == expected[i].Value);
                    Check(result[i].CopyStoredNumericKey().SequenceEqual(expected[i].CopyStoredNumericKey()));
                    Check(result[i].LinkToValue.SequenceEqual(expected[i].LinkToValue));
                }
            }
        }
    }

    private static void StoredNumericKeys(DBreezeEngine db)
    {
        const string name = "decimal-stored";
        const decimal number = 9999999999999960065m;
        // At this Log10 threshold both encodings occur in existing files.
        byte[] shorter = Convert.FromHexString("F0204FCE5E3E24DE0EF882CA000013");
        byte[] longer = Convert.FromHexString("F1033B2E3C9FD07C9B18D9E1000014");
        byte[] canonical = number.To_15_bytes_array_BigEndian();
        bool useShort = canonical.AsSpan().SequenceEqual(shorter);
        Check(useShort || canonical.AsSpan().SequenceEqual(longer));
        byte[] other = useShort ? longer : shorter;
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(name, "f-stored", "d-stored", "wide-stored");
        tx.Insert(name, other, 71);
        tx.Insert(name, number, 92);
        tx.Insert("f-stored", 0.5f, 4);
        tx.Insert("d-stored", double.MaxValue, 9);
        tx.Insert("wide-stored", canonical.Append((byte)1).ToArray(), 77);
        tx.Commit();

        foreach (bool lazy in new[] { false, true })
        foreach (bool scope in new[] { false, true })
        {
            tx.ValuesLazyLoadingIsOn = lazy;
            var rows = tx.SelectNumericForwardFromTo<decimal, int>(name, number, true, number, true, scope).ToArray();
            Check(rows.Length == 2 && rows.All(r => r.Key == number));
            // Both historical ranks must still participate, including when
            // the first result is enough and the other cursor is abandoned.
            Check(rows[0].CopyStoredNumericKey()[0] < rows[1].CopyStoredNumericKey()[0]);
            Check(tx.SelectNumericBackwardFromTo<decimal, int>(name, number, true, number, true, scope)
                .First().Value == rows[1].Value);
            var selected = rows.Single(r => r.Value == 71);
            Check(rows.Single(r => r.Value == 92).CopyStoredNumericKey().SequenceEqual(canonical));
            byte[] copy = selected.CopyStoredNumericKey();
            Check(copy.SequenceEqual(other));
            copy[0] ^= 1;
            Check(selected.CopyStoredNumericKey().SequenceEqual(other));
            var backward = tx.SelectNumericBackwardFromTo<decimal, int>(name, number, true, number, true, scope);
            Check(backward.Select(r => r.Value).SequenceEqual(rows.Reverse().Select(r => r.Value)));
            Check(backward.Single(r => r.Value == 71).CopyStoredNumericKey().SequenceEqual(other));
        }
        byte[] key = tx.SelectForward<decimal, int>(name).Single(r => r.Value == 71).CopyStoredNumericKey();
        tx.Insert(name, key, 83);
        Check(tx.Select<byte[], int>(name, other).Value == 83 && tx.Select<decimal, int>(name, number).Value == 92);
        tx.Rollback();
        Check(tx.Select<byte[], int>(name, key).Value == 71);
        tx.RemoveKey(name, key);
        tx.Commit();
        Check(tx.Count(name) == 1 && tx.Select<decimal, int>(name, number).Value == 92);
        Check(tx.SelectForward<float, int>("f-stored").Single().CopyStoredNumericKey().SequenceEqual(0.5f.To_4_bytes_array_BigEndian()));
        Check(tx.SelectForward<double, int>("d-stored").Single().CopyStoredNumericKey().SequenceEqual(double.MaxValue.To_9_bytes_array_BigEndian()));

        try { tx.Select<decimal, int>(name, 0m).CopyStoredNumericKey(); throw new Exception("Missing key accepted."); }
        catch (InvalidOperationException) { }
        try { tx.SelectForward<decimal, int>("wide-stored").Single().CopyStoredNumericKey(); throw new Exception("Wide key accepted."); }
        catch (InvalidDataException) { }
    }
}
