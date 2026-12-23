using DBreeze;
using DBreeze.HNSW;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorSourceTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW coordinates: " + step);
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
                ChangeModes(db);
                External(db);
                Verify(db);
            }
            if (mode == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened);
        }
    }

    private static F Options(int prefix) => new()
    {
        QuantityOfLogicalProcessorToCompute = 1,
        TurboQuant = new TurboQuantParams
        {
            Mode = prefix == 6 ? eTurboQuantMode.MSE :
                prefix == 7 ? eTurboQuantMode.InnerProduct : eTurboQuantMode.None,
            BitWidth = 6, RandomSeed = -14
        }
    };

    private static float[] Point(int axis)
    {
        var point = new float[8];
        point[axis] = 1;
        return point;
    }

    private static void Prefix(Transaction tx, string table, long id, int expected)
    {
        for (int p = 5; p <= 7; p++)
            Check(tx.Select<byte[], byte[]>(table, p.ToIndex(id)).Exists == (p == expected), table + " prefix " + p);
    }

    private static void Read(DBreezeEngine db, int prefix, int axis)
    {
        float[] first = null;
        foreach (int mode in new[] { 5, 6, 7 })
        {
            using var tx = db.GetTransaction();
            var options = Options(mode);
            Prefix(tx, "history", 7, prefix);
            var point = tx.VectorsGetByExternalId("history", [7], options).Single().Item2;
            Check(Array.IndexOf(point, point.Max()) == axis, "current axis");
            first ??= point;
            Check(point.SequenceEqual(first) && tx.VectorsGetAll("history", options).Single().Item2.SequenceEqual(first),
                "same coordinates through all readers");
            var hit = tx.VectorsSearchSimilar("history", Point(axis), 2, options).Single();
            Check(hit.externalId == 7 && Math.Abs(1 - point[axis] - hit.distance) < 0.00001f, "search current point");
        }
    }

    private static void ChangeModes(DBreezeEngine db)
    {
        void Write(int prefix, int axis, bool undo = false)
        {
            using var tx = db.GetTransaction();
            var p = Options(prefix);
            tx.VectorsInsert("history", [(7, Point(axis))], p);
            Prefix(tx, "history", 7, prefix);
            var current = tx.VectorsGetByExternalId("history", [7], p).Single().Item2;
            Check(Array.IndexOf(current, current.Max()) == axis, "own write");
            if (undo) tx.Rollback();
            else tx.Commit();
        }
        Write(5, 0);
        Write(6, 1);
        Read(db, 6, 1);
        Write(7, 2);
        Read(db, 7, 2);
        Write(5, 3, true);
        Read(db, 7, 2);
        using (var tx = db.GetTransaction())
        {
            tx.VectorsRemove("history", [7], Options(7));
            tx.Commit();
            Prefix(tx, "history", 7, 7);
            Check(tx.VectorsGetByExternalId("history", [7], Options(7), false).Single().Item2 != null,
                "soft delete retains coordinates");
        }
        Write(5, 3);
        using (var seed = db.GetTransaction())
        {
            seed.VectorsInsert("mixed", [(1, Point(0)), (2, Point(1))], Options(6));
            seed.Commit();
        }
        using var mixed = db.GetTransaction();
        mixed.VectorsInsert("mixed", [(2, Point(2))], Options(7));
        mixed.Commit();
        Prefix(mixed, "mixed", 1, 6);
        Prefix(mixed, "mixed", 2, 7);
    }

    private static void Expect<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (Exception ex) when (ex.GetBaseException() is T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void External(DBreezeEngine db)
    {
        var options = Options(5);
        var doubles = new D { QuantityOfLogicalProcessorToCompute = 1 };
        using (var seed = db.GetTransaction())
        {
            seed.SynchronizeTables("local", "double");
            seed.VectorsInsert("local", [(1, Point(0))], Options(6));
            seed.VectorsInsert("double", [(1, [1, 0])], doubles);
            seed.Commit();
        }
        using var tx = db.GetTransaction();

        int calls = 0;
        bool swap = false;
        int failure = 0;
        options.GetItem = id =>
        {
            if (++calls == 2 && failure == 1) return null;
            if (calls == 2 && failure == 2) throw new IOException("second point");
            return Point((id == 1) == swap ? 1 : 0);
        };
        doubles.GetItem = id => [0, 1];
        tx.SynchronizeTables("external", "double", "local");
        tx.VectorsInsert("local", [(1, Point(0))], options);
        tx.VectorsInsert("external", [(1, Point(0)), (2, Point(1))], options);
        tx.VectorsInsert("double", [(1, [0, 1])], doubles);
        tx.Commit();
        Prefix(tx, "external", 1, 0);
        Prefix(tx, "local", 1, 0);
        Prefix(tx, "double", 1, 0);

        long Search() => tx.VectorsSearchSimilar("external", Point(0), 1, options).Single().externalId;
        calls = 0;
        Check(Search() == 1 && calls == 2, "one load per distance");
        foreach (int kind in new[] { 1, 2 })
        {
            failure = kind;
            calls = 0;
            if (kind == 1) Expect<InvalidDataException>(() => Search());
            else Expect<IOException>(() => Search());
            failure = 0;
            calls = 0;
            swap = !swap;
            Check(Search() == (swap ? 2 : 1) && calls == 2, "retry after interrupted search");
        }
        Check(tx.VectorsGetByExternalId("double", [1], doubles).Single().Item2[1] == 1, "double loader");
    }

    private static void Verify(DBreezeEngine db)
    {
        Read(db, 5, 3);
        using var tx = db.GetTransaction();
        Check(tx.VectorsGetAll<float[]>("external").All(r => r.Item2 == null), "missing float loader");
        Check(tx.VectorsGetByExternalId<double[]>("double", [1]).Single().Item2 == null, "missing double loader");
        Expect<InvalidDataException>(() => tx.VectorsSearchSimilar("double", new double[] { 1, 0 }).ToList());
        var p = Options(6);
        Expect<ArgumentNullException>(() => tx.VectorsSearchSimilar("mixed", (float[])null, 1, p).ToList());
        foreach (int size in new[] { 0, 1, 7, 9, 65 })
        {
            var query = new float[size];
            if (size > 0) query[0] = 1;
            Expect<ArgumentException>(() => tx.VectorsSearchSimilar("mixed", query, 1, p).ToList());
            Check(tx.VectorsSearchSimilar("mixed", Point(2), 1, p).Single().externalId == 2, "correct query after error");
        }
        var d = new D { QuantityOfLogicalProcessorToCompute = 1, GetItem = id => [1, 0] };
        tx.Rollback();
        foreach (int size in new[] { 0, 1, 3, 65 })
            Expect<ArgumentException>(() => tx.VectorsSearchSimilar("double", new double[size], 1, d).ToList());
        Check(tx.VectorsSearchSimilar("double", new double[] { 1, 0 }, 1, d).Single().distance == 0, "double retry");
    }
}
