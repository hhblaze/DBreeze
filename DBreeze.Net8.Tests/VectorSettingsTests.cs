using DBreeze.HNSW;
using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using DBreeze.Utils;
using Mode = DBreeze.DBreezeConfiguration.eStorage;
using F = DBreeze.Transactions.Transaction.VectorTableParameters<float[]>;
using D = DBreeze.Transactions.Transaction.VectorTableParameters<double[]>;

internal static class VectorSettingsTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    private static void Check(bool ok, string step)
    {
        if (!ok) throw new InvalidOperationException("HNSW settings: " + step);
    }

    private static void Invalid(Action action, string parameter)
    {
        try { action(); }
        catch (ArgumentException ex) when (ex.ParamName == parameter) { return; }
        throw new InvalidOperationException("Expected invalid " + parameter);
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
                Exercise(db);
                Append(db);
                Verify(db);
            }
            if (mode == Mode.MEMORY) continue;
            using var reopened = Open();
            Verify(reopened);
        }
    }

    private static F Options() => new() { QuantityOfLogicalProcessorToCompute = 1, BucketSize = 1 };

    private static void Exercise(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        tx.SynchronizeTables("read", "side", "f", "d", "q", "legacy");
        tx.Insert("side", 1, 23);
        var f = Options();
        var d = new D { QuantityOfLogicalProcessorToCompute = 1 };
        foreach (int size in new[] { 0, -1 })
        {
            f.BucketSize = d.BucketSize = size;
            Check(tx.VectorsCount("read", f) == 0, "read-only binding");
            float[] untouched = [3, 4];
            Invalid(() => tx.VectorsInsert("read", [(1, untouched)], Options()), "BucketSize");
            Check(untouched[0] == 3, "insert rejected before normalization");
            Invalid(() => tx.VectorsInsert("f", [(1, [1, 0])], f), "BucketSize");
            Invalid(() => tx.VectorsInsert("d", [(1, [1, 0])], d), "BucketSize");
        }
        f.BucketSize = d.BucketSize = 1;
        d.TurboQuant = null;
        tx.VectorsInsert("d", [(1, [1, 0])], d);
        f.TurboQuant = null;
        Invalid(() => tx.VectorsInsert("f", [(1, [1, 0])], f), "TurboQuant");
        f.TurboQuant = new TurboQuantParams { Mode = (eTurboQuantMode)3 };
        Invalid(() => tx.VectorsInsert("f", [(1, [1, 0])], f), "TurboQuant.Mode");
        f.TurboQuant.Mode = eTurboQuantMode.MSE;
        f.TurboQuant.BitWidth = 9;
        Invalid(() => tx.VectorsInsert("f", [(1, [1, 0])], f), "TurboQuant.BitWidth");
        Check(!tx.SelectForward<byte[], byte[]>("f").Any(), "invalid insert wrote rows");
        f.TurboQuant.BitWidth = 0;
        tx.VectorsInsert("f", [(1, [1, 0])], f);

        var q = Options();
        q.TurboQuant.Mode = eTurboQuantMode.InnerProduct;
        q.TurboQuant.BitWidth = 9;
        Check(tx.VectorsCount("q", q) == 0, "initial binding");
        q.TurboQuant.Mode = (eTurboQuantMode)3;
        Invalid(() => tx.VectorsInsert("q", [(1, [0, 1])], q), "TurboQuant.Mode");
        q.TurboQuant.Mode = eTurboQuantMode.InnerProduct;
        q.TurboQuant.BitWidth = 10;
        Invalid(() => tx.VectorsInsert("q", [(1, [0, 1])], q), "TurboQuant.BitWidth");
        q.TurboQuant.BitWidth = 9;
        tx.VectorsInsert("q", [(1, [0, 1])], q);
        tx.VectorsInsert("legacy", [(1, [1, 0])], Options());
        tx.Commit();

        // Older writers could persist the first node in bucket 1, with no row for bucket 0.
        byte[] bucket = tx.Select<byte[], byte[]>("legacy", 3.ToIndex(0)).Value;
        byte[] node = tx.Select<byte[], byte[]>("legacy", 2.ToIndex(0, 0)).Value;
        byte[] address = tx.Select<byte[], byte[]>("legacy", 4.ToIndex(1L)).Value;
        bucket[0] = 2; // Biser signed 1
        address[3] = 1;
        tx.RemoveKey("legacy", 3.ToIndex(0));
        tx.RemoveKey("legacy", 2.ToIndex(0, 0));
        tx.Insert("legacy", 3.ToIndex(1), bucket);
        tx.Insert("legacy", 2.ToIndex(1, 0), node);
        tx.Insert("legacy", 4.ToIndex(1L), address);
        tx.Commit();
    }

    private static void Append(DBreezeEngine db)
    {
        using var next = db.GetTransaction();
        var sparse = Options();
        Check(next.VectorsGetByExternalId("legacy", [1], sparse).Single().Item1 == 1, "legacy address");
        next.VectorsInsert("legacy", [(2, [0, 1])], sparse);
        next.VectorsInsert("legacy", [(3, [1, 1])], sparse);
        next.Commit();
    }

    private static void Verify(DBreezeEngine db)
    {
        using var tx = db.GetTransaction();
        Check(tx.Select<int, int>("side", 1).Value == 23, "unrelated change");
        Check(tx.VectorsCount("f", Options()) == 1 && tx.VectorsCount<double[]>("d") == 1, "retry");
        Check(tx.Select<byte[], byte[]>("f", 5.ToIndex(1L)).Exists, "disabled quantization");
        var q = Options();
        q.TurboQuant.Mode = eTurboQuantMode.InnerProduct;
        q.TurboQuant.BitWidth = 9;
        Check(tx.Select<byte[], byte[]>("q", 7.ToIndex(1L)).Exists &&
            tx.VectorsGetByExternalId("q", [1], q).Single().Item2.Length == 2, "quantized coordinates");
        Check(tx.VectorsGetAll("legacy", Options()).Select(v => v.Item1).SequenceEqual([1L, 2L, 3L]),
            "sparse rollover");
        for (int id = 1; id <= 3; id++)
            Check(tx.Select<byte[], byte[]>("legacy", 4.ToIndex((long)id)).Value[3] == id, "bucket ID");
    }
}
