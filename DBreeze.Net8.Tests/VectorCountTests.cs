using DBreeze;
using DBreeze.HNSW;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorCountTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW counts: " + step);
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
                foreach (bool useDouble in new[] { false, true })
                    foreach (bool preload in new[] { false, true })
                        Exercise(db, useDouble, preload);
                SameBucket(db);
                SwitchReader(db);
                OptionsAndRollback(db);
                Verify(db);
            }
            if (mode == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened);
        }
    }

    private static readonly F Floats = new() { QuantityOfLogicalProcessorToCompute = 1, BucketSize = 2 };
    private static readonly D Doubles = new() { QuantityOfLogicalProcessorToCompute = 1, BucketSize = 2 };

    private static void Counts(Transaction tx, string table, long live, long deleted)
    {
        Check(tx.VectorsCount(table, Floats) == live && tx.VectorsCount(table, Doubles) == live &&
            tx.VectorsCount(table, Floats, true) == deleted && tx.VectorsCount(table, Doubles, true) == deleted,
            $"{table} expected {live} live and {deleted} deleted");
    }

    private static void Insert(Transaction tx, string table, bool useDouble, int id)
    {
        if (useDouble) tx.VectorsInsert(table, [(id, new double[] { 1, id })], Doubles);
        else tx.VectorsInsert(table, [(id, new float[] { 1, id })], Floats);
    }

    private static void Remove(Transaction tx, string table, bool useDouble, long id)
    {
        if (useDouble) tx.VectorsRemove(table, [id, id], Doubles);
        else tx.VectorsRemove(table, [id, id], Floats);
    }

    private static void Exercise(DBreezeEngine db, bool useDouble, bool preload)
    {
        string table = (useDouble ? "d" : "f") + (preload ? "-pre" : "-late");
        using (var seed = db.GetTransaction())
        {
            for (int id = 1; id <= 4; id++) Insert(seed, table, useDouble, id);
            seed.Commit();
        }
        using var tx = db.GetTransaction();
        foreach (bool abort in new[] { true, false })
        {
            if (preload) Counts(tx, table, 4, 0);
            Remove(tx, table, useDouble, 1);
            Remove(tx, table, !useDouble, 3);
            Counts(tx, table, 2, 2);
            if (abort)
            {
                tx.Rollback();
                tx.Rollback();
                Counts(tx, table, 4, 0);
                tx.Rollback();
            }
            else
            {
                tx.Commit();
                tx.Commit();
                Counts(tx, table, 2, 2);
            }
        }

        // Rebind from the metadata precision to the actual coordinate type.
        Insert(tx, table, useDouble, 1);
        Insert(tx, table, useDouble, 5);
        Counts(tx, table, 4, 2);
        Remove(tx, table, !useDouble, 5);
        Counts(tx, table, 3, 3);
        try
        {
            Insert(tx, table, !useDouble, 6);
            throw new Exception("Mixed coordinate write was accepted");
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains(table)) { }
        tx.Commit();
        Counts(tx, table, 3, 3);
        Remove(tx, table, !useDouble, 4);
        tx.Rollback();
        Counts(tx, table, 3, 3);
    }

    private static void SameBucket(DBreezeEngine db)
    {
        const string t = "one";
        using (var seed = db.GetTransaction())
        {
            seed.VectorsInsert(t, [(1, [1, 0]), (2, [0, 1]), (3, [-1, 0]), (4, [0, -1])],
                new F { QuantityOfLogicalProcessorToCompute = 1, BucketSize = 32 });
            seed.Commit();
        }
        using var tx = db.GetTransaction();
        Counts(tx, t, 4, 0);
        tx.VectorsRemove(t, [1], Floats);
        tx.VectorsRemove(t, [3], Doubles);
        Counts(tx, t, 2, 2);
        tx.Commit();
        Counts(tx, t, 2, 2);
    }

    private static void SwitchReader(DBreezeEngine db)
    {
        const string t = "external";
        var f = new F { QuantityOfLogicalProcessorToCompute = 1, GetItem = id => id == 1 ? [1, 0] : [0, 1] };
        var d = new D { QuantityOfLogicalProcessorToCompute = 1, GetItem = id => id == 1 ? [1, 0] : [0, 1] };
        using (var seed = db.GetTransaction())
        {
            seed.VectorsInsert(t, [(1, [1, 0]), (2, [0, 1])], f);
            seed.Commit();
        }
        using var tx = db.GetTransaction();
        Check(tx.VectorsCount(t, d) == 2, "metadata before coordinates");
        using (var active = tx.VectorsGetAll(t, f).GetEnumerator())
        {
            Check(active.MoveNext(), "active float reader");
            try
            {
                tx.VectorsGetAll(t, d).ToList();
                throw new Exception("Graph switched during enumeration");
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains(t)) { }
            Check(active.MoveNext(), "reader can continue after rejected switch");
        }
        Check(tx.VectorsSearchSimilar(t, new float[] { 1, 0 }, 1, f).Single().externalId == 1, "float read");
        Check(tx.VectorsSearchSimilar(t, new double[] { 0, 1 }, 1, d).Single().externalId == 2, "double read");
        tx.VectorsRemove(t, [1], f);
        // Keep the first float loader and discard the previous search bucket.
        tx.VectorsInsert(t, [(3, [0, 1])], new F { GetItem = _ => throw new Exception("changed binding") });
        Counts(tx, t, 2, 1);
        tx.Commit();
    }

    private static void OptionsAndRollback(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("left", "right");
        var badSize = new F { BucketSize = 0 };
        Check(tx.VectorsCount("left", Doubles) == 0 && tx.VectorsCount("left", badSize) == 0, "metadata options");
        try
        {
            Insert(tx, "left", false, 1);
            throw new Exception("Metadata binding lost");
        }
        catch (ArgumentOutOfRangeException e) when (e.ParamName == "BucketSize") { }
        Insert(tx, "right", true, 1);
        Counts(tx, "right", 1, 0);
        tx.Rollback();
        Insert(tx, "left", false, 1);
        Insert(tx, "right", true, 2);
        Remove(tx, "right", false, 2);
        Counts(tx, "left", 1, 0);
        Counts(tx, "right", 0, 1);
        tx.Commit();
        tx.Insert("left", 4.ToIndex(9L), new byte[] { 128, 0, 0, 0, 128, 0, 0, 99 });
        try
        {
            tx.VectorsRemove("left", [1, 9], Doubles);
            throw new Exception("Missing node was accepted");
        }
        catch (InvalidDataException) { }
        try
        {
            tx.Commit();
            throw new Exception("Partial removal was committed");
        }
        catch (InvalidOperationException) { }
        tx.Rollback();
        Counts(tx, "left", 1, 0);
        Counts(tx, "right", 0, 1);
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        foreach (string t in new[] { "f-pre", "f-late", "d-pre", "d-late" })
        {
            Counts(tx, t, 3, 3);
            var ids = t[0] == 'd' ? tx.VectorsGetAll(t, Doubles).Select(x => x.Item1)
                                  : tx.VectorsGetAll(t, Floats).Select(x => x.Item1);
            Check(ids.SequenceEqual([1L, 2L, 4L]), t + " IDs");
        }
        Counts(tx, "left", 1, 0);
        Counts(tx, "right", 0, 1);
        Counts(tx, "one", 2, 2);
        Check(tx.VectorsGetAll("one", Floats).Select(x => x.Item1).SequenceEqual([2L, 4L]), "single bucket");
        Counts(tx, "external", 2, 1);
        Check(tx.VectorsGetAll("external", Floats).Select(x => x.Item1).SequenceEqual([2L, 3L]), "external IDs");
    }
}
