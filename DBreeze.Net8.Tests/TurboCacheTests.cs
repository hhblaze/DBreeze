using DBreeze;
using DBreeze.HNSW;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class TurboCacheTests
{
    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("TurboQuant " + step);
    }

    private static F Options(eTurboQuantMode mode, int width, int seed) => new()
    {
        QuantityOfLogicalProcessorToCompute = 1,
        TurboQuant = new TurboQuantParams { Mode = mode, BitWidth = width, RandomSeed = seed }
    };

    private static float[] Point() => [3, -4, 5, 6, 8, 1, -2, 9, 7];

    internal static void Run(string root)
    {
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            DBreezeEngine Open() => new(new DBreezeConfiguration { Storage = storage, DBreezeDataFolderName = path });
            using (var db = Open())
            {
                foreach (var mode in new[] { eTurboQuantMode.None, eTurboQuantMode.MSE, eTurboQuantMode.InnerProduct })
                    Ownership(db, mode);
                Doubles(db);
                Widths(db);
                Verify(db);
            }
            if (storage == Mode.DISK)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }

        // Trigger concurrent first use from independent engines with the same seed.
        var encoded = new byte[8][];
        Parallel.For(0, encoded.Length, i =>
        {
            using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = Mode.MEMORY });
            encoded[i] = Encode(db, -245, 3);
        });
        Check(encoded.All(x => x.SequenceEqual(encoded[0])), "concurrent first use");
    }

    private static void Ownership(DBreezeEngine db, eTurboQuantMode mode)
    {
        var p = Options(mode, 3, int.MaxValue - 7);
        var shared = Point();
        var query = Point();
        string table = "vectors" + (int)mode;
        using var tx = db.GetTransaction();
        tx.VectorsInsert(table, [(1, shared), (2, shared)], p);
        Check(shared.SequenceEqual(Point()), "insert " + mode);
        shared[0] = 900;
        tx.Commit();
        var hits = tx.VectorsSearchSimilar(table, query, 2, p).ToList();
        Check(query.SequenceEqual(Point()) && hits.Count == 2, "query " + mode);
        var rows = tx.VectorsGetByExternalId(table, [1, 2], p).ToArray();
        Check(rows.Length == 2 && rows[0].Item2.SequenceEqual(rows[1].Item2)
            && rows[0].Item2[0] != 900, "alias " + mode);
        if (mode == eTurboQuantMode.None) return;
        int prefix = mode == eTurboQuantMode.MSE ? 6 : 7;
        Check(tx.Select<byte[], byte[]>(table, prefix.ToIndex(1L)).Value.SequenceEqual(
            tx.Select<byte[], byte[]>(table, prefix.ToIndex(2L)).Value), "shared input " + mode);
    }

    private static void Doubles(DBreezeEngine db)
    {
        var d = new D { QuantityOfLogicalProcessorToCompute = 1 };
        double[] input = [3, 4], query = [9, 12];
        using var tx = db.GetTransaction();
        tx.VectorsInsert("doubles", [(1, input)], d);
        tx.Commit();
        Check(tx.VectorsSearchSimilar("doubles", query, 1, d).Single().externalId == 1, "double hit");
        Check(input.SequenceEqual(new double[] { 3, 4 }) && query.SequenceEqual(new double[] { 9, 12 }),
            "double ownership");
    }

    private static byte[] Encode(DBreezeEngine db, int seed, int width)
    {
        using var tx = db.GetTransaction();
        var p = Options(eTurboQuantMode.InnerProduct, width, seed);
        string name = "q" + seed + "_" + width;
        tx.VectorsInsert(name, [(1, Point())], p);
        tx.Commit();
        return tx.Select<byte[], byte[]>(name, 7.ToIndex(1L)).Value;
    }

    private static void Widths(DBreezeEngine db)
    {
        var first = Encode(db, -561, 1);
        var second = Encode(db, -561, 2);
        Check(first.Length == 15 && first[2] == 1 && second[2] == 2, "one-bit header");
        first[2] = 2;
        Check(first.SequenceEqual(second), "legacy sign and centroid bits");
        for (int seed = 0; seed < 36; seed++) Encode(db, seed, 3);
        Check(Encode(db, -561, 2).SequenceEqual(second), "regeneration");
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        float[] Read(int width) => tx.VectorsGetByExternalId("q-561_" + width, [1],
            Options(eTurboQuantMode.InnerProduct, width, -561)).Single().Item2;
        Check(Read(1).SequenceEqual(Read(2)), "decoded widths");
    }
}
