using DBreeze;
using DBreeze.Transactions;
using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

// V2-003. The same public checks run against packaged assemblies without hooks.
internal static class Release147Tests
{
    private static readonly Assembly Library = typeof(DBreezeEngine).Assembly;
    private static readonly FieldInfo Handler = Library.GetType("DBreeze.Storage.DurabilityTestHooks")?
        .GetField("Handler", BindingFlags.NonPublic | BindingFlags.Static);

    internal static void Run(string root, int repetitions = 1)
    {
        if (repetitions < 1) throw new ArgumentOutOfRangeException(nameof(repetitions));
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Library.Location)));
        Console.WriteLine($"V2-003 {Library.GetName().Version} {hash} hooks={Handler != null} CPUs={Environment.ProcessorCount}");
        foreach (Mode mode in new[] { Mode.MEMORY, Mode.DISK })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            DBreezeEngine Open() => new(new DBreezeConfiguration { Storage = mode, DBreezeDataFolderName = path });
            var afterOpen = new List<Action<DBreezeEngine>>();
            var afterUpdate = new List<Action<DBreezeEngine>>();
            using (var db = Open())
            {
                foreach (string scenario in new[] { "same", "direct", "split", "one", "full" })
                for (int i = 0; i < repetitions; i++)
                {
                    Case<float>(db, scenario, i, afterOpen, afterUpdate,
                        (tx, name, rows, p) => tx.VectorsInsert(name, rows, p),
                        (tx, name, v, p) => tx.VectorsSearchSimilar(name, v, 1, p).Single().externalId);
                    Case<double>(db, scenario, i, afterOpen, afterUpdate,
                        (tx, name, rows, p) => tx.VectorsInsert(name, rows, p),
                        (tx, name, v, p) => tx.VectorsSearchSimilar(name, v, 1, p).Single().externalId);
                }
                if (mode == Mode.MEMORY)
                {
                    afterOpen.ForEach(f => f(db));
                    afterUpdate.ForEach(f => f(db));
                }
            }
            if (mode == Mode.DISK)
            {
                using (var db = Open()) afterOpen.ForEach(f => f(db));
                using (var db = Open()) afterUpdate.ForEach(f => f(db));
            }
            Console.WriteLine($"PASS V2-003 {mode} graphs={afterOpen.Count}");
        }
    }

    private delegate void Insert<T>(Transaction tx, string name, List<(long, T[])> rows, Transaction.VectorTableParameters<T[]> p);
    private delegate long Nearest<T>(Transaction tx, string name, T[] v, Transaction.VectorTableParameters<T[]> p);

    private static void Case<T>(DBreezeEngine db, string scenario, int repeat,
        List<Action<DBreezeEngine>> afterOpen, List<Action<DBreezeEngine>> afterUpdate,
        Insert<T> insert, Nearest<T> nearest) where T : IFloatingPointIeee754<T>
    {
        string name = $"{typeof(T).Name}-{scenario}-{repeat}";
        var p = new Transaction.VectorTableParameters<T[]>
        {
            BucketSize = scenario == "full" ? 1 : 32,
            QuantityOfLogicalProcessorToCompute = scenario == "one" ? 1 : 2
        };
        T[] Pair(int x, int y) => [T.CreateChecked(x), T.CreateChecked(y)];
        void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidDataException($"V2-003 {name} {detail}");
        }
        void Search(Transaction tx) => Check(nearest(tx, name, Pair(3, 4), p) == 1, "search");
        void AddPair(Transaction tx) => insert(tx, name, [(2, Pair(4, 3)), (3, Pair(0, -2))], p);

        void Verify(Transaction tx, bool updated)
        {
            long[] ids = updated ? [1, 2, 3, 4] : [1, 2, 3];
            var index = tx.SelectForward<byte[], byte[]>(name).Where(r => r.Key[0] == 4)
                .ToDictionary(r => BinaryPrimitives.ReadInt64BigEndian(r.Key.AsSpan(1)) ^ long.MinValue, r => r.Value);
            Check(index.Keys.Order().SequenceEqual(ids), "04 IDs");
            var addresses = new HashSet<string>();
            foreach (var (id, addr) in index)
            {
                Check(addr.Length == 8 && addresses.Add(Convert.ToHexString(addr)), $"duplicate or invalid 04 for {id}");
                Check(tx.Select<byte[], byte[]>(name, [2, .. addr]).Exists, $"missing node {id}");
            }
            if (scenario == "full") Check(index.Values.Select(a => BinaryPrimitives.ReadInt32BigEndian(a))
                .Distinct().Count() == ids.Length, "reused full bucket");
            Check(tx.VectorsCount(name, p) == ids.Length, "count");
            // Both public reads also resolve each stored node and check its owner.
            var all = tx.VectorsGetAll(name, p, false).ToDictionary(e => e.Item1, e => e.Item2);
            Check(all.Keys.Order().SequenceEqual(ids), "enumeration");
            foreach (long id in ids)
            {
                var (actual, v) = tx.VectorsGetByExternalId(name, [id], p).Single();
                (double x, double y) = id switch
                {
                    1 => (0.6, 0.8), 2 when updated => (-0.8, 0.6),
                    2 => (0.8, 0.6), 3 => (0, -1), _ => (-1, 0)
                };
                Check(id == actual && v.Length == 2 && v.SequenceEqual(all[id]) &&
                    Math.Abs(double.CreateChecked(v[0]) - x) < 1e-5 &&
                    Math.Abs(double.CreateChecked(v[1]) - y) < 1e-5, $"coordinates {id}");
                Check(nearest(tx, name, v, p) == id, $"nearest {id}");
            }
        }

        using (var seed = db.GetTransaction())
        {
            insert(seed, name, [(1, Pair(3, 4))], p);
            seed.Commit();
        }
        if (scenario == "split")
        {
            using var reader = db.GetTransaction();
            Search(reader);
        }
        using (var writer = db.GetTransaction())
        {
            if (scenario != "direct" && scenario != "split") Search(writer);
            if (Handler != null && Environment.ProcessorCount > 1 && repeat == 0 && scenario == "same")
                CheckWriters(() => AddPair(writer));
            else AddPair(writer);
            writer.Commit();
        }
        afterOpen.Add(engine =>
        {
            using var tx = engine.GetTransaction();
            Verify(tx, false);
            insert(tx, name, [(4, Pair(-1, 0))], p);
            tx.Rollback();
            Verify(tx, false);
            tx.VectorsRemove(name, [2], p);
            tx.Commit();
            Check(tx.VectorsCount(name, p) == 2 && !tx.VectorsGetByExternalId(name, [2], p).Any(), "remove");
            insert(tx, name, [(2, Pair(-4, 3)), (4, Pair(-1, 0))], p);
            tx.Commit();
            Search(tx);
            AddPair(tx);
            tx.Rollback();
            Verify(tx, true);
            tx.RemoveAllKeys(name, true);
            insert(tx, name, [(1, Pair(3, 4))], p);
            tx.Commit();
            Search(tx);
            if (Handler != null && Environment.ProcessorCount > 1 && repeat == 0 && scenario == "same")
            {
                CheckWriters(() => AddPair(tx), injectFailure: true);
                bool refused = false;
                try { tx.Commit(); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused, "commit after worker failure");
                tx.Rollback();
                Search(tx);
            }
            AddPair(tx);
            tx.Commit();
        });
        afterUpdate.Add(engine =>
        {
            using var tx = engine.GetTransaction();
            Verify(tx, false);
        });
    }

    // Stop both writers after bucket selection, before either graph reads Count for its first new node.
    private static void CheckWriters(Action write, bool injectFailure = false)
    {
        using var ready = new CountdownEvent(2);
        var selected = new string[2];
        object previous = Handler.GetValue(null);
        void Observe(string point)
        {
            if (!point.StartsWith("hnsw.writer.", StringComparison.Ordinal)) return;
            var parts = point.Split('.');
            int worker = int.Parse(parts[2]);
            selected[worker] = parts[3];
            ready.Signal();
            if (!ready.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("HNSW writers did not overlap.");
            if (selected[0] == selected[1]) throw new InvalidDataException("Shared HNSW bucket " + point);
            if (injectFailure && worker == 1) throw new IOException("V2-003 test failure");
        }
        try
        {
            Handler.SetValue(null, (Action<string>)Observe);
            try { write(); }
            catch (AggregateException e) when (injectFailure &&
                e.Flatten().InnerExceptions.All(x => x is IOException { Message: "V2-003 test failure" })) { return; }
            if (!ready.IsSet || injectFailure) throw new InvalidOperationException("Missing V2-003 checkpoint.");
        }
        finally { Handler.SetValue(null, previous); }
    }
}
