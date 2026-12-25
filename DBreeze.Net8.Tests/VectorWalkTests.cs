using DBreeze;
using DBreeze.Transactions;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorWalkTests
{
    private static void Check(bool value, string step)
    {
        if (!value) throw new InvalidOperationException("HNSW traversal: " + step);
    }

    internal static void Run(string root)
    {
        foreach (var mode in new[] { DBreezeConfiguration.eStorage.MEMORY, DBreezeConfiguration.eStorage.DISK })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            DBreezeEngine Open() => new(new DBreezeConfiguration { Storage = mode, DBreezeDataFolderName = path });
            using (var db = Open())
            {
                Build(db);
                Verify(db);
                VersionChange(db);
            }
            if (mode == DBreezeConfiguration.eStorage.DISK)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }
    }

    // Unit vectors with deliberate ties. The external loader follows the
    // pairwise algorithm and supplies exactly the same coordinates.
    private static float[] Point(long id)
    {
        int n = (int)(id + 600);
        var point = new float[17];
        point[n % 17] = (n & 1) == 0 ? 1 : -1;
        return point;
    }

    private static readonly F Local = new() { QuantityOfLogicalProcessorToCompute = 1 };
    private static readonly F External = new() { QuantityOfLogicalProcessorToCompute = 1, GetItem = Point };
    private static readonly D Doubles = new() { QuantityOfLogicalProcessorToCompute = 1 };

    private static void Build(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("ties", "external", "double");
        var points = Enumerable.Range(0, 1100).Select(i => ((long)i - 600, Point(i - 600))).ToList();
        tx.VectorsInsert("ties", points, Local);
        tx.VectorsInsert("external", points, External);
        tx.VectorsInsert("double", Enumerable.Range(0, 260)
            .Select(i => ((long)i, new double[] { 1, i, i % 11 - 5, 2 - i % 7 })).ToList(), Doubles);
        tx.Commit();
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var expected = tx.SelectForward<byte[], byte[]>("external").ToArray();
        var actual = tx.SelectForward<byte[], byte[]>("ties").Where(row => row.Key[0] != 5).ToArray();
        Check(expected.Length == actual.Length && actual.Length >= 2201, "graph row count");
        for (int i = 0; i < actual.Length; ++i)
            Check(actual[i].Key.SequenceEqual(expected[i].Key) && actual[i].Value.SequenceEqual(expected[i].Value),
                $"tie topology at row {i}");

        foreach (int k in new[] { 10, 1, 15, 10, 30, 200, 10 })
        {
            var target = Point(k);
            var expectedHits = tx.VectorsSearchSimilar("external", target, k, External).ToArray();
            var found = tx.VectorsSearchSimilar("ties", target, k, Local).ToArray();
            Check(expectedHits.SequenceEqual(found), $"tie order at k={k}");
            Check(target.SequenceEqual(Point(k)), "input array changed");
        }

        double[] query = { 1, 5, -2, 0 };
        var first = tx.VectorsSearchSimilar("double", query, 10, Doubles).ToArray();
        Check(first.Length == 10, "double count");
        Check(tx.VectorsSearchSimilar("double", query, 10, Doubles).First() == first[0], "early dispose");
        try
        {
            _ = tx.VectorsSearchSimilar("double", new double[] { 1, 5 }, 10, Doubles).First();
            throw new InvalidOperationException("Expected a query dimension error.");
        }
        catch (AggregateException e) when (e.Flatten().InnerExceptions.All(error => error is ArgumentException)) { }
        catch (ArgumentException) { }
        Check(first.SequenceEqual(tx.VectorsSearchSimilar("double", query, 10, Doubles)), "retry");
        tx.VectorsInsert("double", new List<(long, double[])> { (999, query) }, Doubles);
        Check(tx.VectorsSearchSimilar("double", query, 10, Doubles).First().externalId == 999, "read draft");
        tx.Rollback();
        Check(first.SequenceEqual(tx.VectorsSearchSimilar("double", query, 10, Doubles)), "rollback");
    }

    private static void VersionChange(DBreezeEngine db)
    {
        const string name = "version";
        using (var writer = db.GetTransaction())
        {
            writer.VectorsInsert(name, Enumerable.Range(0, 192)
                .Select(i => ((long)i, new float[] { 1, i - 95, 0 })).ToList(), Local);
            writer.Commit();
        }
        using var reader = db.GetTransaction();
        float[] query = { 1, 0, 0 };
        long Nearest() => reader.VectorsSearchSimilar(name, query, 10, Local).First().externalId;
        Check(Nearest() == 95 && Nearest() == 95 && Nearest() == 95, "warm read");
        // Use the ordinary stored coordinate format to isolate invalidation
        // from the separate lifetime of bucket metadata and entry points.
        var coordinates = reader.SelectForward<byte[], byte[]>(name).Where(r => r.Key[0] == 5)
            .Select(r => (r.Key, r.Value)).ToArray();
        Exception failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var tx = db.GetTransaction();
                tx.Insert(name, coordinates[95].Key, coordinates[0].Value);
                tx.Insert(name, coordinates[96].Key, coordinates[95].Value);
                tx.Commit();
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.Start();
        thread.Join();
        if (failure != null) throw failure;
        Check(Nearest() == 96 && Nearest() == 96, "old coordinates reused after commit");
    }
}
