#nullable enable
using DBreeze;
using DBreeze.Deployment;
using static DBreeze.Deployment.ExactNumericKeys;
using Indexes = DBreeze.Deployment.ExactNumericIndexes;
using M = System.Collections.Generic.KeyValuePair<decimal, byte[]?>;
using D = System.Collections.Generic.KeyValuePair<double, byte[]?>;
using F = System.Collections.Generic.KeyValuePair<float, byte[]?>;

internal static class ExactNumericTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Exact numeric index failure at {line}.");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    internal static void Run(string root)
    {
        Check(DecimalKey(0m).SequenceEqual(DecimalKey(new decimal(0, 0, 0, true, 28))));
        Check(DecimalKey(1m).SequenceEqual(DecimalKey(1.00m)));
        Check(DoubleKey(-0d) == DoubleKey(0d) && SingleKey(-0f) == SingleKey(0f));
        Expect<ArgumentOutOfRangeException>(() => DoubleKey(double.NaN));
        Expect<ArgumentOutOfRangeException>(() => SingleKey(float.PositiveInfinity));
        Expect<FormatException>(() => ReadSingle(-1));
        Expect<FormatException>(() => ReadSingle(int.MinValue));
        Expect<FormatException>(() => ReadDouble(long.MaxValue));
        Expect<FormatException>(() => ReadDecimal(Convert.FromHexString("80000000000000000000000001")));
        Expect<FormatException>(() => ReadDouble(-1));
        Expect<FormatException>(() => ReadDecimal(new byte[15]));
        Expect<FormatException>(() => ReadDecimal(new byte[13]));

        // Each split of the 29-digit significand, including full 9-digit groups.
        for (decimal p = 1m; ; p *= 10)
        {
            foreach (decimal value in new[] { p - 1, p, p + 1 })
            foreach (bool negative in new[] { false, true })
            for (byte scale = 0; scale <= 28; scale++)
            {
                int[] b = decimal.GetBits(value);
                decimal n = new decimal(b[0], b[1], b[2], negative, scale);
                Check(ReadDecimal(DecimalKey(n)) == n);
            }
            if (p == 1e28m) break;
        }

        CheckKeyLengths(Path.Combine(root, Guid.NewGuid().ToString("N")));
        string path = Path.Combine(root, Guid.NewGuid().ToString("N"));
        M[] m = [new(decimal.MinValue, null), new(-1e-28m, []), new(0, [0]), new(1e-28m, [1]),
            new(999999999999993.9m, [2]), new(999999999999994m, [3]), new(decimal.MaxValue, [4])];
        D[] d = [new(double.MinValue, null), new(-double.Epsilon, []), new(0, [1]), new(double.Epsilon, [2]),
            new(1d, [6]), new(Math.BitIncrement(1d), [7]), new(double.MaxValue, [9])];
        F[] f = [new(float.MinValue, [0]), new(1f, [1]), new(MathF.BitIncrement(1f), [2]), new(float.MaxValue, [3])];
        using (var db = new DBreezeEngine(path))
        {
            using (var tx = db.GetTransaction())
            {
                tx.Insert("original", 1d, 6);
                tx.Insert("original", Math.BitIncrement(1d), 7);
                tx.Commit();
            }
            Expect<InvalidOperationException>(() => Indexes.Double.BuildNew(db, "original", 7, d));
            Expect<InvalidDataException>(() => Indexes.Decimal.Verify(db, "missing-index", 7, m));
            Check(!db.Scheme.IfUserTableExists("missing-index"));
            Expect<InvalidDataException>(() => Indexes.Decimal.BuildNew(db, "duplicate", 2, [new(1m, [1]), new(1.00m, [2])]));
            Expect<InvalidDataException>(() => Indexes.Decimal.BuildNew(db, "order", 2, [m[3], m[0]]));
            Expect<InvalidDataException>(() => Indexes.Double.BuildNew(db, "zeros", 2, [new(-0d, [1]), new(+0d, [2])]));
            Expect<InvalidDataException>(() => Indexes.Single.BuildNew(db, "short", 5, f));
            Expect<InvalidDataException>(() => Indexes.Single.BuildNew(db, "long", 3, f));
            int pass = 0;
            IEnumerable<M> Unstable()
            {
                pass++;
                yield return new M(1m, pass == 1 ? null : []);
            }
            Expect<InvalidDataException>(() => Indexes.Decimal.BuildNew(db, "changed", 1, Unstable()));
            Expect<ArgumentOutOfRangeException>(() => Indexes.Double.BuildNew(db, "infinite", 2,
                [new(0, [0]), new(double.PositiveInfinity, [1])]));
            Indexes.Decimal.BuildNew(db, "amount", 7, m);
            Indexes.Double.BuildNew(db, "price", 7, d);
            Indexes.Single.BuildNew(db, "ratio", 4, f);
        }
        using (var db = new DBreezeEngine(path))
        {
            Indexes.Decimal.Verify(db, "amount", 7, m);
            Indexes.Double.Verify(db, "price", 7, d);
            Indexes.Single.Verify(db, "ratio", 4, f);
            Expect<InvalidDataException>(() => Indexes.Decimal.Verify(db, "amount", 7, m.Reverse()));
            using var tx = db.GetTransaction();
            foreach (string name in new[] { "duplicate", "order", "zeros", "short", "long", "changed", "infinite" })
                Check(tx.Count(name) == 0);
            Check(tx.Count("original") == 1 && tx.Select<double, int>("original", 1d).Value == 7);
            Check(tx.Select<long, byte[]>("price", DoubleKey(1d)).Value.Single() == 6);
            Check(tx.Select<long, byte[]>("price", DoubleKey(Math.BitIncrement(1d))).Value.Single() == 7);
            Check(tx.SelectForwardFromTo<byte[], byte[]>("amount", DecimalKey(999999999999993.9m), true,
                DecimalKey(999999999999994m), true).Count() == 2);
        }
    }

    private static void CheckKeyLengths(string path)
    {
        byte[] price = new byte[sizeof(long)];
        byte[] ratio = new byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(price, DoubleKey(1d) ^ long.MinValue);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ratio, SingleKey(1f) ^ int.MinValue);
        byte[] amount = DecimalKey(1m);
        using (var db = new DBreezeEngine(path))
        {
            void Write(string name, byte[] key)
            {
                using var tx = db.GetTransaction();
                tx.Insert(name, key, new byte[] { 77 });
                tx.Commit();
            }

            foreach (var (name, key) in new[] { ("price", price), ("ratio", ratio), ("amount", amount) })
            {
                Write(name + "Long", [.. key, 5]);
                Write(name + "Short", key[..^1]);
                Write(name + "Empty", []);
            }
        }

        using var reopened = new DBreezeEngine(path);
        foreach (string suffix in new[] { "Long", "Short", "Empty" })
        {
            Expect<InvalidDataException>(() => Indexes.Double.Verify(reopened, "price" + suffix, 1, [new(1d, [77])]));
            Expect<InvalidDataException>(() => Indexes.Single.Verify(reopened, "ratio" + suffix, 1, [new(1f, [77])]));
            Expect<InvalidDataException>(() => Indexes.Decimal.Verify(reopened, "amount" + suffix, 1, [new(1m, [77])]));
        }
        using var read = reopened.GetTransaction();
        Check(!read.Select<long, byte[]>("priceLong", DoubleKey(1d)).Exists);
        Check(!read.Select<int, byte[]>("ratioLong", SingleKey(1f)).Exists);
        Check(read.Select<byte[], byte[]>("priceLong", [.. price, 5]).Value.Single() == 77);
    }
}
