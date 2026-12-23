using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorCycleTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static readonly F Floats = new() { QuantityOfLogicalProcessorToCompute = 1 };
    private static readonly D Doubles = new() { QuantityOfLogicalProcessorToCompute = 1 };
    private const long Special = uint.MaxValue;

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
                BadInputs(db);
                RollbackAndRetry(db);
                RepeatedCommit(db);
                ExternalFailure(db);
                Verify(db);
            }
            if (mode != Mode.MEMORY)
            {
                using var reopened = Open();
                Verify(reopened);
            }
        }
    }

    private static void BadInputs(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("vectors", "side");
        tx.VectorsInsert("vectors", [(1L, new float[] { 1, 0 })], Floats);
        tx.Commit();
        tx.Insert("side", 42, 17);
        tx.VectorsInsert("vectors", [(2L, new float[] { 0, 1 })], Floats);
        var batch = Enumerable.Range(10, 1000).Select(i => ((long)i, new float[] { 3, 4 })).ToList();
        batch.Add((1020, null));
        batch.Add((1, [1, 1]));
        Throws<ArgumentNullException>(() => tx.VectorsInsert("vectors", batch, Floats));
        Check(batch[0].Item2[0] == 3, "Input was normalized before validation");
        batch[1000] = (1020, [1]);
        Throws<ArgumentException>(() => tx.VectorsInsert("vectors", batch, Floats));
        Throws<ArgumentException>(() => tx.VectorsInsert("vectors", [(1L, new float[] { 1, 0, 0 })], Floats));
        Check(tx.VectorsCount("vectors", Floats) == 2, "Unfinished batch");
        tx.VectorsInsert("vectors", [(3L, new float[] { 1, 1 })], Floats);
        tx.Commit();
    }

    private static void RollbackAndRetry(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("vectors", "double");
        tx.VectorsInsert("double", [(Special, new double[] { 1, 0 })], Doubles);
        tx.Commit();
        foreach (bool search in new[] { false, true })
        {
            tx.VectorsInsert("vectors", [(1L, new float[] { 0, 1 }), (4L, new float[] { 3, 4 })], Floats);
            tx.VectorsInsert("double", [(1L, new double[] { 0, 1 })], Doubles);
            tx.VectorsRemove("double", [Special], Doubles);
            if (search) _ = tx.VectorsSearchSimilar("vectors", new float[] { 0, 1 }, 10, Floats).ToArray();
            tx.Rollback();
            Check(tx.VectorsCount("vectors", Floats) == 3, "Rollback count");
            Check(tx.VectorsCount("double", Doubles) == 1, "Rollback double");
            Check(tx.VectorsGetByExternalId("vectors", [1], Floats).Single().Item2[0] == 1, "Rollback coordinates");
            Check(tx.VectorsSearchSimilar("vectors", new float[] { 1, 0 }, 10, Floats).First().externalId == 1, "Rollback search");
            tx.Commit();
        }
        tx.VectorsInsert("vectors", [(4L, new float[] { 5, 6 })], Floats);
        using var cursor = tx.VectorsSearchSimilar("vectors", new float[] { 1, 0 }, 10, Floats).GetEnumerator();
        Check(cursor.MoveNext(), "No search result");
        tx.Rollback();
        cursor.Dispose();
        tx.Commit();
        Throws<ArgumentException>(() => tx.VectorsInsert("double", [(Special, new double[] { 1 })], Doubles));
        tx.VectorsInsert("double", [(2L, new double[] { 0, 1 })], Doubles);
        tx.Commit();
    }

    private static void RepeatedCommit(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.VectorsInsert("edges", [(0L, new float[] { 1, 0 })], Floats);
        tx.Commit();
        tx.VectorsInsert("edges", [(Special, new float[] { 0, 1 })], Floats);
        tx.Commit();
        tx.Commit();
    }

    private static void ExternalFailure(DBreezeEngine db)
    {
        bool fail = false;
        var options = new F
        {
            QuantityOfLogicalProcessorToCompute = 1,
            GetItem = id => fail && id == 2 ? throw new IOException("test loader") : new float[] { 1, id }
        };
        using var tx = db.GetTransaction();
        tx.VectorsInsert("external", [(1L, new float[] { 1, 1 }), (2L, new float[] { 1, 2 })], options);
        tx.Commit();
        fail = true;
        try { tx.VectorsInsert("external", [(1L, new float[] { 1, 5 })], options); }
        catch (Exception ex) when (ex.GetBaseException() is IOException) { fail = false; }
        Check(!fail, "External loader was not called");
        Throws<InvalidOperationException>(tx.Commit);
        Throws<InvalidOperationException>(() => tx.VectorsCount("external", options));
        tx.Rollback();
        Check(tx.VectorsCount("external", options) == 2, "External rollback");
        tx.VectorsInsert("external", [(3L, new float[] { 1, 3 })], options);
        tx.Commit();
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Check(tx.Select<int, int>("side", 42).Value == 17, "Earlier insert lost");
        Check(tx.VectorsCount("vectors", Floats) == 3 && tx.VectorsCount("vectors", Floats, true) == 0, "Count or deletion leaked");
        Check(tx.VectorsGetAll("vectors", Floats).Select(r => r.Item1).SequenceEqual(new long[] { 1, 2, 3 }), "Address leaked");
        Check(tx.VectorsGetByExternalId("vectors", [1], Floats).Single().Item2[0] == 1, "Replacement leaked");
        Check(tx.VectorsGetAll("double", Doubles).Select(r => r.Item1).SequenceEqual(new long[] { 2, Special }), "Invalid double IDs");
        Check(tx.VectorsCount("external", Floats) == 3, "External retry");
        Check(tx.VectorsSearchSimilar("edges", new float[] { 0, 1 }, 10, Floats).First().externalId == Special, "Missing entry edge");
        Check(tx.Select<byte[], byte[]>("edges", 2.ToIndex(0, 1)).Exists, "Virtual node collision");
    }
}
