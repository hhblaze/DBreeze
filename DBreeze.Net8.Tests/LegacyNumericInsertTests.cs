using DBreeze;
using DBreeze.DataTypes;
using DBreeze.Deployment;
using System.Numerics;
using static DBreeze.Deployment.NumericInsertResult;

internal static class LegacyNumericInsertTests
{
    private static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!ok) throw new Exception($"Numeric insert assertion failed at line {line}");
    }

    private static void Pair<K>(DBreezeEngine db, string name, K one, K adjacent, K zero, K other)
        where K : struct, IFloatingPointIeee754<K>
    {
        using (var tx = db.GetTransaction())
        {
            Check(tx.InsertNumericIfAbsent(name, adjacent, 7) == InexactKey);
            Check(!db.Scheme.IfUserTableExists(name));
            tx.SynchronizeTables(name, name + "-old", "side");
            tx.Insert("side", name, 5);
            Check(tx.InsertNumericIfAbsent(name, one, 6) == Inserted);
            Check(tx.InsertNumericIfAbsent(name, adjacent, 7) == InexactKey);
            Check(tx.InsertNumericIfAbsent(name, one, 8) == Exists);
            Check(tx.InsertNumericIfAbsent(name, -one, 9) == Inserted);
            Check(tx.InsertNumericIfAbsent(name, -adjacent, 10) == InexactKey);
            Check(tx.InsertNumericIfAbsent(name, zero, 11) == Inserted);
            Check(tx.InsertNumericIfAbsent(name, -zero, 12) == Exists);
            tx.Insert(name + "-old", adjacent, 13);
            tx.Commit();
            Check(tx.InsertNumericIfAbsent(name + "-old", one, 14) == Exists);
            Check(tx.InsertNumericIfAbsent(name, one, 15) == Exists);
            Check(tx.InsertNumericIfAbsent(name, other, 16) == Inserted);
            tx.Rollback();
            Check(!tx.Select<K, int>(name, other).Exists);
            Check(tx.InsertNumericIfAbsent(name, other, 17) == Inserted);
            tx.Commit();
        }
    }

    private static void Verify<K>(DBreezeEngine db, string name, K one, K zero, K other)
        where K : struct, IFloatingPointIeee754<K>
    {
        using var tx = db.GetTransaction();
        Check(tx.Count(name) == 4 && tx.Count(name + "-old") == 1);
        Check(tx.Select<K, int>(name, one).Value == 6);
        Check(tx.Select<K, int>(name, -one).Value == 9);
        Check(tx.Select<K, int>(name, zero).Value == 11);
        Check(tx.Select<K, int>(name, other).Value == 17);
        Check(tx.Select<K, int>(name + "-old", one).Value == 13);
        Check(tx.Select<string, int>("side", name).Value == 5);
        foreach (var row in tx.SelectForward<byte[], int>(name))
            Check(row.Key.SequenceEqual(DataTypesConvertor.ConvertKey(DataTypesConvertor.ConvertBack<K>(row.Key))));
    }

    private static byte[] Alias => DataTypesConvertor.ConvertKey(9999999999999960065m)[0] == 0xF0
        ? Convert.FromHexString("F1033B2E3C9FD07C9B18D9E1000014")
        : Convert.FromHexString("F0204FCE5E3E24DE0EF882CA000013");

    private static void DecimalKeys(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("price", "zero", "old", "scales");
        Check(tx.InsertNumericIfAbsent("price", 1.00m, 1) == Inserted);
        Check(tx.InsertNumericIfAbsent("price", 1m, 2) == Exists);
        Check(tx.InsertNumericIfAbsent("price", -1.0m, 3) == Inserted);
        Check(tx.InsertNumericIfAbsent("price", -1.00m, 2) == Exists);
        Check(tx.InsertNumericIfAbsent("price", 1.01m, 4) == Inserted);
        Check(tx.InsertNumericIfAbsent("price", decimal.MaxValue, 5) == Inserted);
        Check(tx.InsertNumericIfAbsent("price", decimal.MaxValue - 1, 6) == Inserted);
        Check(tx.InsertNumericIfAbsent("zero", new decimal(0, 0, 0, true, 28), (byte[])null) == Inserted);
        for (byte scale = 0; scale <= 28; scale++)
            foreach (bool negative in new[] { true, false })
                Check(tx.InsertNumericIfAbsent("zero", new decimal(0, 0, 0, negative, scale), Array.Empty<byte>()) == Exists);

        // A writer on another platform can count a different number of digits here.
        const decimal edge = 9999999999999960065m;
        Check(DataTypesConvertor.ConvertBack<decimal>(Alias) == edge);
        tx.Insert("old", Alias, 11);
        tx.Insert("scales", 2.0m, 7);
        tx.Insert("scales", 2.00m, 8);
        tx.Commit();
        Check(tx.InsertNumericIfAbsent("old", edge, 9) == Exists);
        Check(tx.InsertNumericIfAbsent("scales", 2m, 9) == Exists);
        tx.RemoveKey("scales", 2.0m);
        Check(tx.InsertNumericIfAbsent("scales", 2m, 9) == Exists);
        tx.RemoveKey("scales", 2.00m);
        Check(tx.InsertNumericIfAbsent("scales", 2m, 10) == Inserted);
        tx.Rollback();
        Check(tx.InsertNumericIfAbsent("scales", 2m, 9) == Exists);
        tx.RemoveKey("scales", 2.0m);
        tx.RemoveKey("scales", 2.00m);
        Check(tx.InsertNumericIfAbsent("scales", 2m, 12) == Inserted);
        tx.Commit();
    }

    private static void DecimalBranches(DBreezeEngine db)
    {
        const string name = "branches";
        using var tx = db.GetTransaction();
        tx.Insert(name, 1000.01m, 1);
        tx.Insert(name, 1000.02m, 2);
        tx.Insert(name, -1000.01m, 3);
        tx.Insert(name, -1000.02m, 4);
        tx.Commit();

        // Alternate dirty paths and aliases with different scales. Switching
        // back to a branch must see the writer's new rows before commit.
        tx.RemoveKey(name, 1000.02m);
        Check(tx.InsertNumericIfAbsent(name, -1000.010m, 90) == Exists);
        Check(tx.InsertNumericIfAbsent(name, 1000.020m, 92) == Inserted);
        Check(tx.InsertNumericIfAbsent(name, -1000.020m, 94) == Exists);
        Check(tx.InsertNumericIfAbsent(name, 1000.02m, 95) == Exists);
        tx.Rollback();
        Check(tx.Select<decimal, int>(name, 1000.02m).Value == 2);
        Check(!tx.Select<decimal, int>(name, 1000.020m).Exists);

        tx.Insert(name, 1000.02m, 12);
        Check(tx.InsertNumericIfAbsent(name, -1000.010m, 91) == Exists);
        tx.Insert(name, -1000.02m, 14);
        Check(tx.InsertNumericIfAbsent(name, 1000.010m, 93) == Exists);
        tx.Commit();
    }

    internal static void Run(string root)
    {
        foreach (bool disk in new[] { false, true })
        {
            string dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
            using var memory = disk ? null : new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
            using (var writer = disk ? new DBreezeEngine(dir) : null)
            {
                var db = writer ?? memory;
                using (var tx = db.GetTransaction())
                {
                    foreach (double d in new[] { double.MaxValue, double.MinValue, Math.BitDecrement(double.MaxValue) })
                        Check(tx.InsertNumericIfAbsent("rejected", d, 0) == InexactKey);
                    try { tx.InsertNumericIfAbsent("rejected", Half.One, 0); Check(false); }
                    catch (NotSupportedException) { }
                    try { tx.InsertNumericIfAbsent("rejected", float.NaN, 0); Check(false); }
                    catch (ArgumentOutOfRangeException) { }
                    try { tx.InsertNumericIfAbsent("rejected", double.PositiveInfinity, 0); Check(false); }
                    catch (ArgumentException) { }
                    Check(!db.Scheme.IfUserTableExists("rejected"));
                    Check(tx.InsertNumericIfAbsent("blobs", 1f, (byte[])null) == Inserted);
                    Check(tx.InsertNumericIfAbsent("blobs", 2f, Array.Empty<byte>()) == Inserted);
                    Check(tx.InsertNumericIfAbsent("blobs", 1f, Array.Empty<byte>()) == Exists);
                    tx.Commit();
                }
                PendingNumbers(db);
                DecimalKeys(db);
                DecimalBranches(db);
                Pair(db, "single", 1f, MathF.BitIncrement(1f), -0f, float.Epsilon);
                Pair(db, "double", 1d, Math.BitIncrement(1d), -0d, double.Epsilon);
            }
            using var reopened = disk ? new DBreezeEngine(dir) : null;
            var reader = reopened ?? memory;
            Verify(reader, "single", 1f, 0f, float.Epsilon);
            Verify(reader, "double", 1d, 0d, double.Epsilon);
            using var check = reader.GetTransaction();
            Check(check.Count("queued") == 1 && check.Select<decimal, int>("queued", 1.00m).Value == 71);
            Check(check.Count("deleted") == 1 && check.Select<decimal, int>("deleted", 1m).Value == 92);
            Check(check.Count("floating") == 1 && check.Select<double, int>("floating", 1d).Value == 47);
            Check(check.Count("zeros") == 1 && check.SelectForward<decimal, int>("zeros").Single().Value == 14);
            var blob = check.Select<float, byte[]>("blob", 1f);
            Check(blob.Exists && blob.Value == null);
            Check(check.Select<int, int>("other", 1).Value == 41 && check.Count("rolled") == 0);
            Check(check.Count("branches") == 4);
            Check(check.Select<decimal, int>("branches", 1000.01m).Value == 1);
            Check(check.Select<decimal, int>("branches", 1000.02m).Value == 12);
            Check(check.Select<decimal, int>("branches", -1000.01m).Value == 3);
            Check(check.Select<decimal, int>("branches", -1000.02m).Value == 14);
            Check(check.Count("price") == 5 && check.Select<decimal, int>("price", 1.00m).Value == 1);
            Check(!check.Select<decimal, int>("price", 1m).Exists);
            Check(check.Select<decimal, int>("price", -1.0m).Value == 3);
            Check(check.Select<decimal, int>("price", 1.01m).Value == 4);
            Check(check.Select<decimal, int>("price", decimal.MaxValue).Value == 5);
            Check(check.Select<decimal, int>("price", decimal.MaxValue - 1).Value == 6);
            Check(check.Count("zero") == 1 && check.Select<decimal, byte[]>("zero", new decimal(0,0,0,true,28)).Value == null);
            Check(check.Count("old") == 1 && check.Select<byte[], int>("old", Alias).Value == 11);
            Check(check.Count("scales") == 1 && check.Select<decimal, int>("scales", 2m).Value == 12);
            var row = check.Select<float, byte[]>("blobs", 1f);
            Check(row.Exists && row.Value == null);
            Check(check.Select<float, byte[]>("blobs", 2f).Value is { Length: 0 });
        }
    }

    private static void PendingNumbers(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("queued", "deleted", "floating", "blob", "other", "rolled", "zeros");
        tx.Insert("deleted", 1.00m, 20);
        tx.Commit();

        tx.InsertRandomKeySorter("other", 1, 41);
        tx.InsertRandomKeySorter("queued", 1.00m, 71);
        tx.RemoveRandomKeySorter("deleted", 1.00m);
        tx.InsertRandomKeySorter("zeros", new decimal(0, 0, 0, true, 28), 14);
        tx.InsertRandomKeySorter("floating", 1d, 15);
        tx.InsertRandomKeySorter("blob", 1f, (byte[])null);

        var owner = tx.RandomKeySorter;
        tx.RandomKeySorter = null;
        try
        {
            Check(tx.InsertNumericIfAbsent("floating", Math.BitIncrement(1d), 92) == InexactKey);
            Check(!tx.Select<double, int>("floating", 1d).Exists);
            Check(tx.InsertNumericIfAbsent("floating", 1d, 92) == Exists);
            Check(tx.InsertNumericIfAbsent("queued", 1m, 92) == Exists);
            Check(tx.InsertNumericIfAbsent("deleted", 1m, 92) == Inserted);
            Check(tx.InsertNumericIfAbsent("zeros", 0m, 92) == Exists);
            Check(tx.InsertNumericIfAbsent("blob", 1f, new byte[] { 5 }) == Exists);
            Check(tx.Select<double, int>("floating", 1d).Value == 15);
            Check(tx.Select<decimal, int>("queued", 1.00m).Value == 71);
            Check(!tx.Select<int, int>("other", 1).Exists);
        }
        finally { tx.RandomKeySorter = owner; }
        tx.Commit();

        tx.InsertRandomKeySorter("rolled", 3d, 5);
        Check(tx.InsertNumericIfAbsent("rolled", 4d, 6) == Inserted);
        Check(tx.Count("rolled") == 2);
        tx.Rollback();
        tx.RemoveRandomKeySorter("floating", 1d);
        Check(tx.InsertNumericIfAbsent("floating", 1d, 47) == Inserted);
        tx.Commit();
    }
}
