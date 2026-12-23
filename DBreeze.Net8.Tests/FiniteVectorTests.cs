using DBreeze;
using DBreeze.HNSW;
using DBreeze.Storage.RemoteInstance;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class FiniteVectorTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("Finite vectors " + step);
    }

    private static void Invalid(Action action, string parameter)
    {
        try { action(); }
        catch (ArgumentException ex) when (ex.ParamName == parameter) { return; }
        throw new InvalidOperationException("Expected invalid " + parameter);
    }

    private static F Options(eTurboQuantMode mode) => new()
    {
        QuantityOfLogicalProcessorToCompute = 1,
        TurboQuant = new TurboQuantParams { Mode = mode, BitWidth = 5 }
    };

    private static readonly D Doubles = new() { QuantityOfLogicalProcessorToCompute = 1 };

    internal static void Run(string root)
    {
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = storage, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null
                };
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                foreach (var mode in new[] { eTurboQuantMode.None, eTurboQuantMode.MSE, eTurboQuantMode.InnerProduct })
                    Batch(db, mode);
                DoubleBatch(db);
                Verify(db);
                if (storage == Mode.MEMORY)
                {
                    Boundaries(db);
                    External(db);
                }
            }
            if (storage == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened);
        }
    }

    private static void Batch(DBreezeEngine db, eTurboQuantMode mode)
    {
        string table = "vectors" + (int)mode;
        var p = Options(mode);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table, "side");
        tx.VectorsInsert(table, [(1, [1, 0])], p);
        tx.Commit();
        tx.Insert("side", (int)mode, 17);
        tx.VectorsInsert(table, [(2, [0, 1])], p);
        var points = Enumerable.Range(1, 1000).Select(i => ((long)i, new float[] { -3, 4 })).ToList();
        points.Add((1001, [1, float.NaN]));
        Invalid(() => tx.VectorsInsert(table, points, p), "vectors");
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
        {
            Invalid(() => tx.VectorsInsert(table, [(1, [bad, 0]), (1, [-1, 0])], p), "vectors");
            Invalid(() => tx.VectorsSearchSimilar(table, [bad, 2f], 2, p).ToList(), "queryVector");
        }
        Check(tx.VectorsCount(table, p) == 2, "partial batch");
        tx.VectorsInsert(table, [(3, [float.MaxValue, -float.MaxValue])], p);
        tx.Commit();
        tx.VectorsInsert(table, [(4, [1, 1])], p);
        Invalid(() => tx.VectorsInsert(table, [(4, [float.NaN, 1])], p), "vectors");
        tx.Rollback();
    }

    private static void DoubleBatch(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.VectorsInsert("wide", [(1, [1, 0])], Doubles);
        foreach (double bad in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            Invalid(() => tx.VectorsInsert("wide", [(1, [0, 1]), (2, [bad, 0])], Doubles), "vectors");
            Invalid(() => tx.VectorsSearchSimilar("wide", [1d, bad], 2, Doubles).ToList(), "queryVector");
        }
        tx.VectorsInsert("wide", [(2, [double.MaxValue, -double.MaxValue])], Doubles);
        tx.Commit();
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        foreach (var mode in new[] { eTurboQuantMode.None, eTurboQuantMode.MSE, eTurboQuantMode.InnerProduct })
        {
            var p = Options(mode);
            string table = "vectors" + (int)mode;
            Check(tx.Select<int, int>("side", (int)mode).Value == 17, "independent table");
            Check(tx.VectorsCount(table, p) == 3, "committed count");
            var rows = tx.VectorsGetByExternalId(table, [1, 2, 3], p).ToDictionary(x => x.Item1, x => x.Item2);
            Check(rows.Count == 3 && rows[1][0] > 0.5f && rows[2][1] > 0.5f, "prior IDs");
            Check(rows[3][0] > 0.4f && rows[3][1] < -0.4f, "large single");
            var hits = tx.VectorsSearchSimilar(table, new float[] { float.MaxValue, -float.MaxValue }, 3, p).ToList();
            Check(hits.Count == 3 && hits[0].externalId == 3 && hits.All(x => float.IsFinite(x.distance)), "large query");
        }
        var values = tx.VectorsGetByExternalId("wide", [1, 2], Doubles).ToDictionary(x => x.Item1, x => x.Item2);
        Check(values[1][0] == 1 && Math.Abs(values[2][0] - Math.Sqrt(0.5)) < 1e-14, "double direction");
        var first = tx.VectorsSearchSimilar("wide", new double[] { double.MaxValue, -double.MaxValue }, 2, Doubles).First();
        Check(first.externalId == 2 && Math.Abs(first.distance) < 1e-14, "large double query");
    }

    private static void Boundaries(DBreezeEngine db)
    {
        var p = Options(eTurboQuantMode.None);
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("d", "f");
        foreach (int d in new[] { 1, 3, 4, 7, 8, 9, 15, 16, 17, 31, 32, 33, 65, 1536 })
        {
            var f = new float[d];
            var v = new double[d];
            foreach (int i in new[] { 0, d / 2, d - 1 })
            {
                f[i] = float.NaN;
                v[i] = double.PositiveInfinity;
                Invalid(() => tx.VectorsInsert("f", [(1, f)], p), "vectors");
                Invalid(() => tx.VectorsInsert("d", [(1, v)], Doubles), "vectors");
                Invalid(() => tx.VectorsSearchSimilar("f", f, 1, p).ToList(), "queryVector");
                Invalid(() => tx.VectorsSearchSimilar("d", v, 1, Doubles).ToList(), "queryVector");
                f[i] = 0;
                v[i] = 0;
            }
        }
        tx.VectorsInsert("f", [(1, [0, 0])], p);
        tx.VectorsInsert("d", [(1, [0, 0])], Doubles);
        tx.Commit();
        Check(tx.VectorsSearchSimilar("f", new float[2], 1, p).Single().distance == 1, "zero float");
        Check(tx.VectorsSearchSimilar("d", new double[2], 1, Doubles).Single().distance == 1, "zero double");
    }

    private static void External(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        bool valid = true;
        var p = Options(eTurboQuantMode.None);
        p.GetItem = _ => valid ? [1, 0] : [1, float.NaN];
        tx.VectorsInsert("external", [(1, [1, 0])], p);
        tx.Commit();
        valid = false;
        try
        {
            tx.VectorsSearchSimilar("external", new float[] { 1, 0 }, 1, p).ToArray();
            throw new InvalidOperationException("Non-finite external distance accepted");
        }
        catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
        valid = true;
        Check(tx.VectorsSearchSimilar("external", new float[] { 1, 0 }, 1, p).Single().distance == 0, "external retry");
    }
}
