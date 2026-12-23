using DBreeze;
using DBreeze.HNSW;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorIdTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW IDs: " + step);
    }

    internal static void Run(string root)
    {
        foreach (var mode in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = mode == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = mode, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null
                };
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                foreach (int workers in new[] { 1, 2, 3, 4 }) Duplicates(db, workers);
                Deletions(db);
                Quantized(db);
                MissingEntry(db);
                if (mode == Mode.MEMORY) BatchBoundary(db);
                Verify(db);
            }
            if (mode == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened);
        }
    }

    private static void Duplicates(DBreezeEngine db, int workers)
    {
        using var tx = db.GetTransaction();
        var p = new F { QuantityOfLogicalProcessorToCompute = workers };
        string t = "repeat" + workers;
        float[] skipped = [3, 4];
        List<(long, float[])> input = [(7, skipped), (long.MinValue, [0, 1]), (7, [-1, 0]),
            (long.MaxValue, [1, 0]), (7, [0, -1]), (long.MinValue, [0, 1])];
        tx.VectorsInsert(t, input.AsReadOnly(), p);
        Check(skipped.SequenceEqual([3f, 4f]) && input.Count == 6, "superseded input changed");
        Check(tx.VectorsCount(t, p) == 3 && tx.VectorsCount(t, p, true) == 0, "pending duplicate");
        tx.Commit();
        Check(tx.SelectForward<byte[], byte[]>(t).Count(r => r.Key[0] == 2) == 3, "extra node");
        tx.VectorsRemove(t, [7], p);
        Check(tx.VectorsSearchSimilar(t, new float[] { 0, -1 }, 10, p).All(r => r.externalId != 7), "ghost");
        tx.Rollback();
        tx.VectorsInsert(t, [(7, [1, 0]), (7, [-1, 0])], p);
        Check(tx.VectorsCount(t, p) == 3 && tx.VectorsCount(t, p, true) == 1, "one replacement");
        tx.Rollback();
        try
        {
            tx.VectorsInsert(t, [(7, [1]), (7, [-1, 0])], p);
            throw new InvalidOperationException("An invalid superseded vector was accepted.");
        }
        catch (ArgumentException) { }
        tx.Commit();
    }

    private static void Deletions(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var p = new D { QuantityOfLogicalProcessorToCompute = 1 };
        const string t = "search";
        tx.VectorsInsert(t, [(1, [1, 0]), (2, [0, 1])], p);
        tx.Commit();
        long[] Search(int k, bool ignore = true) => tx.VectorsSearchSimilar(t, new double[] { 1, 0 }, k, p, ignore)
            .Select(x => x.externalId).ToArray();
        Check(Search(1).Single() == 1, "initial");
        tx.VectorsRemove(t, [1], p);
        Check(Search(1).Single() == 2 && Search(10).Single() == 2, "cached deleted entry");
        Check(Search(1, false).Single() == 1, "include deleted");
        tx.Commit();
        Check(Search(0).Single() == 2, "quantity zero");
        tx.VectorsRemove(t, [2], p);
        Check(Search(1).Length == 0 && Search(10, false).Length == 2, "all deleted");
        tx.Rollback();
        tx.VectorsInsert(t, [(1, [1, 1]), (1, [-1, 0])], p);
        Check(Search(10, false).Order().SequenceEqual([1L, 2L]), "old address");
        tx.Commit();
    }

    private static void Quantized(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var p = new F { QuantityOfLogicalProcessorToCompute = 1,
            TurboQuant = new TurboQuantParams { Mode = eTurboQuantMode.MSE, BitWidth = 1 } };
        tx.SynchronizeTables("mse", "expected");
        tx.VectorsInsert("mse", [(3, [0, 3]), (2, [1, 2]), (3, [3, 0])], p);
        tx.VectorsInsert("expected", [(2, [1, 2]), (3, [3, 0])], p);
        tx.Commit();
        var rows = tx.SelectForward<byte[], byte[]>("mse").ToList();
        var expected = tx.SelectForward<byte[], byte[]>("expected").ToList();
        Check(rows.Count == expected.Count && rows.Any(r => r.Key[0] == 6), "MSE rows");
        for (int i = 0; i < rows.Count; i++)
            Check(rows[i].Key.SequenceEqual(expected[i].Key) && rows[i].Value.SequenceEqual(expected[i].Value),
                "MSE bytes or graph edges changed");
    }

    private static void MissingEntry(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var p = new F { QuantityOfLogicalProcessorToCompute = 1 };
        tx.VectorsInsert("raw", [(1, [1, 0])], p);
        tx.Commit();
        Check(tx.VectorsCount("raw", p) == 1, "preload");
        byte[] key = 2.ToIndex(0, 0);
        tx.RemoveKey("raw", key);
        try
        {
            tx.VectorsRemove("raw", [1], p);
            throw new InvalidOperationException("Recreated missing entry.");
        }
        catch (InvalidDataException) { }
        Check(!tx.Select<byte[], byte[]>("raw", key).Exists, "recreated from cache");
        tx.Rollback();
        Check(tx.VectorsGetAll("raw", p).Count() == 1, "rollback");
    }

    private static void BatchBoundary(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        var p = new F { QuantityOfLogicalProcessorToCompute = 2, BucketSize = 100 };
        var input = Enumerable.Range(0, 1000).Select(i => ((long)i, new float[] { i + 1, 1 })).ToList();
        input.Add((0, [-1, 0]));
        tx.VectorsInsert("wide", input, p);
        tx.Commit();
        Check(tx.VectorsCount("wide", p) == 1000 && tx.VectorsCount("wide", p, true) == 0, "batch split");
        Check(tx.VectorsGetByExternalId("wide", [0], p).Single().Item2[0] == -1, "final ID");
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        foreach (int workers in new[] { 1, 2, 3, 4 })
        {
            var p = new F { QuantityOfLogicalProcessorToCompute = workers };
            string t = "repeat" + workers;
            Check(tx.VectorsGetAll(t, p).Count() == 3 && tx.VectorsCount(t, p, true) == 0, "external IDs");
            Check(tx.VectorsGetByExternalId(t, [7], p).Single().Item2[1] == -1, "last vector");
            var ids = tx.VectorsSearchSimilar(t, new float[] { 0, -1 }, 10, p).Select(r => r.externalId);
            Check(ids.Order().SequenceEqual([long.MinValue, 7L, long.MaxValue]), "search IDs");
        }
        var d = new D { QuantityOfLogicalProcessorToCompute = 1 };
        Check(tx.VectorsCount("search", d) == 2 && tx.VectorsCount("search", d, true) == 1, "counts");
        foreach (bool ignore in new[] { true, false })
        {
            var ids = tx.VectorsSearchSimilar("search", new double[] { -1, 0 }, 10, d, ignore).ToList();
            Check(ids.Count == 2 && ids[0].externalId == 1 && ids[0].distance == 0, "replacement");
        }
    }
}
