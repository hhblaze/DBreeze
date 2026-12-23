using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorRemoveTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW remove: " + step);
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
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

            var f = new F { QuantityOfLogicalProcessorToCompute = 1 };
            var d = new D { QuantityOfLogicalProcessorToCompute = 1 };
            using (var db = Open())
            {
                ParallelVisibility(db);
                Exercise(db, "single", f);
                Exercise(db, "double", d);
                Verify(db, "single", f);
                Verify(db, "double", d);
            }
            if (mode == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened, "single", f);
            Verify(reopened, "double", d);
        }
    }

    private static void ParallelVisibility(DBreezeEngine db)
    {
        if (Environment.ProcessorCount < 2) return;
        const string name = "worker";
        var options = new F { QuantityOfLogicalProcessorToCompute = 2 };
        using (var seed = db.GetTransaction())
        {
            seed.VectorsInsert(name, [(1, [1, 0]), (2, [0, 1]), (3, [1, 0]), (4, [0, 1])], options);
            seed.Commit();
        }

        foreach (bool dirty in new[] { false, true })
        {
            using var tx = db.GetTransaction();
            tx.ReadVisibilityScopeModifier_DirtyRead = dirty;
            using var both = new CountdownEvent(2);
            int[] workers = new int[2];
            options.GetItem = id =>
            {
                int slot = (int)((id - 1) / 2);
                if (Interlocked.CompareExchange(ref workers[slot], Environment.CurrentManagedThreadId, 0) == 0)
                {
                    both.Signal();
                    if (!both.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("HNSW workers");
                }
                return id % 2 == 1 ? [1, 0] : [0, 1];
            };
            tx.VectorsRemove(name, [2, 4], options);
            var ids = tx.VectorsSearchSimilar(name, [0f, 1f], 10, options).Select(r => r.externalId).Order().ToArray();
            Check(workers[0] != workers[1] && ids.SequenceEqual([1L, 3L]), "parallel writer view");
            Check(tx.ReadVisibilityScopeModifier_DirtyRead == dirty, "public visibility flag");
            tx.Rollback();
        }

        options.GetItem = null;
        using (var tx = db.GetTransaction())
        {
            tx.VectorsRemove(name, [2, 4], options);
            tx.VectorsInsert(name, [(1, [1, 1]), (3, [1, 1])], options);
            tx.Commit();
        }
        using var read = db.GetTransaction();
        Check(read.VectorsCount(name, options) == 2 && read.VectorsCount(name, options, true) == 4,
            "count after parallel replacement");
        Check(read.VectorsGetAll(name, options).Select(v => v.Item1).SequenceEqual([1L, 3L]),
            "replacement did not revive deleted neighbours");
    }

    private static void Exercise<T>(DBreezeEngine db, string table, Transaction.VectorTableParameters<T> p)
        where T : class
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables(table, "side");
        if (p is F f) tx.VectorsInsert(table, [(1, [1, 0]), (7, [0, 1]), (9, [1, 2])], f);
        else tx.VectorsInsert(table, [(1, [1, 0]), (7, [0, 1]), (9, [1, 2])], (D)(object)p);
        tx.Commit();

        byte[] key = 4.ToIndex(6L);
        byte[] owner = tx.Select<byte[], byte[]>(table, 4.ToIndex(7L)).Value;
        // A pre-fix retry could leave both IDs pointing to the node owned by 7.
        foreach (byte[] address in new byte[][] { owner, null, owner[..7], [.. owner, 0],
                     [128,0,0,1,128,0,0,1], [127,255,255,255,128,0,0,1],
                     [128,0,0,0,128,0,0,8], [128,0,0,0,127,255,255,255] })
        {
            tx.Insert<byte[], byte[]>(table, key, address);
            Throws<InvalidDataException>(() => tx.VectorsGetByExternalId(table, [6], p, false).ToArray());
            Throws<InvalidDataException>(() => tx.VectorsGetAll(table, p).ToArray());
            Check(tx.VectorsGetByExternalId(table, [7], p).Single().Item1 == 7, "read lock released");
            tx.Insert("side", 1, 1);
            Throws<InvalidDataException>(() => tx.VectorsRemove(table, [1, 6, 9], p));
            Throws<InvalidOperationException>(() => tx.Commit());
            Throws<InvalidOperationException>(() => tx.VectorsRemove(table, [9], p));
            tx.Rollback();
            tx.Commit();
            Check(!tx.Select<int, int>("side", 1).Exists, "side rollback");
            Check(tx.VectorsCount(table, p, true) == 0, "counter after rollback");
            Check(tx.VectorsGetAll(table, p).Select(v => v.Item1).SequenceEqual([1L, 7L, 9L]), "rollback");
        }

        tx.Insert(table, key, owner);
        Throws<InvalidDataException>(() =>
        {
            if (p is F fp) tx.VectorsInsert(table, [(6, [1, 1])], fp);
            else tx.VectorsInsert(table, [(6, [1, 1])], (D)(object)p);
        });
        Throws<InvalidOperationException>(() => tx.Commit());
        tx.Rollback();

        // A physical address can be in range yet refer to missing or misplaced bytes.
        byte[] record = 2.ToIndex(0, 1);
        byte[] other = tx.Select<byte[], byte[]>(table, 2.ToIndex(0, 2)).Value;
        foreach (bool missing in new[] { true, false })
        {
            if (missing) tx.RemoveKey(table, record);
            else tx.Insert(table, record, other);
            // The chosen node can also be the entry point loaded by the constructor.
            try { tx.VectorsRemove(table, [7], p); throw new InvalidOperationException("bad node accepted"); }
            catch (Exception ex) when (ex.GetBaseException() is InvalidDataException) { }
            tx.Rollback();
        }

        tx.VectorsRemove(table, [6, 7, 7], p);
        tx.Commit();
        tx.VectorsRemove(table, [7], p);
        tx.Commit();
    }

    private static void Verify<T>(DBreezeEngine db, string table, Transaction.VectorTableParameters<T> p)
        where T : class
    {
        using var tx = db.GetTransaction();
        Check(tx.VectorsCount(table, p) == 2 && tx.VectorsCount(table, p, true) == 1, "idempotent removal");
        Check(tx.VectorsGetAll(table, p).Select(v => v.Item1).SequenceEqual([1L, 9L]), "visible IDs");
        Check(tx.VectorsGetByExternalId(table, [6, 7], p, false).Single().Item1 == 7, "deleted ID");
    }
}
