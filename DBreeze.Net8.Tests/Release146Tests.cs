using DBreeze;
using DBreeze.TextSearch;
using DBreeze.Utils;
using DBreeze.Transactions;
using System.Reflection;

// These tests also run against a packaged assembly, without durability hooks.
internal static class Release146Tests
{
    internal static void Run(string root)
    {
        string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        var errors = new List<Exception>();
        void Test(string name, Action action)
        {
            try { action(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { errors.Add(new Exception(name, ex)); }
        }

        foreach (bool recreate in new[] { false, true })
        foreach (bool single in new[] { false, true })
        foreach (string op in new[] { "clear", "searched", "iterator", "again", "rollback", "committed" })
        {
            string name = $"V2-001-{recreate}-{single}-{op}";
            Test(name, () => Vectors(Path.Combine(path, name), recreate, single, op));
        }
        foreach (bool encrypted in new[] { false, true })
            Test($"V2-002 encrypted={encrypted}", () => Queue(Path.Combine(path, "queue" + encrypted), encrypted));
        Test("V2-002 recovery", () => Legacy(Path.Combine(path, "legacy")));
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")
            ?.GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook != null) Test("V2-002 in flight", () => InFlight(Path.Combine(path, "flight"), hook));
        if (errors.Count != 0) throw new AggregateException(errors);
        Directory.Delete(path, true);
    }

    private static void Check(bool success, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new InvalidDataException("V2 regression at line " + line);
    }

    private static void Vectors(string path, bool recreate, bool single, string op)
    {
        var f = new Transaction.VectorTableParameters<float[]> { QuantityOfLogicalProcessorToCompute = 1 };
        var d = new Transaction.VectorTableParameters<double[]> { QuantityOfLogicalProcessorToCompute = 1 };
        void Add(Transaction tx, long id)
        {
            if (single) tx.VectorsInsert("v", [(id, [1, 0])], f);
            else tx.VectorsInsert("v", [(id, [1, 0])], d);
        }
        IEnumerable<long> Search(Transaction tx) => single
            ? tx.VectorsSearchSimilar("v", [1, 0], 10, f).Select(x => x.Item1)
            : tx.VectorsSearchSimilar("v", [1, 0], 10, d).Select(x => x.Item1);

        long[] expected = op == "again" ? [3] : op == "rollback" && !recreate ? [1] : [];
        void Verify(Transaction tx)
        {
            Check(tx.VectorsCount("v", f) == expected.Length && tx.VectorsCount("v", d) == expected.Length);
            Check(tx.VectorsCount("v", d, true) == 0);
            var ids = single ? tx.VectorsGetAll("v", f).Select(x => x.Item1)
                             : tx.VectorsGetAll("v", d).Select(x => x.Item1);
            Check(ids.SequenceEqual(expected));
            Check(Search(tx).SequenceEqual(expected));
            if (expected.Length == 0) Check(tx.Count("v") == 0);
        }

        using (var db = new DBreezeEngine(path))
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables("v", "keep");
            Add(tx, 1);
            if (op is "rollback" or "committed") tx.Commit();
            if (op == "rollback") Add(tx, 2);
            if (op == "searched") Check(Search(tx).Single() == 1);
            var iterator = op == "iterator" ? Search(tx).GetEnumerator() : null;
            if (iterator != null) Check(iterator.MoveNext());
            tx.VectorsInsert("keep", [(9L, [0, 1])], f);
            tx.RemoveAllKeys("v", recreate);
            Check(tx.Count("v") == 0);
            if (op == "again") Add(tx, 3);
            iterator?.Dispose();
            if (op == "rollback") tx.Rollback();
            tx.Commit();
            tx.Commit();
            Verify(tx);
        }
        using (var db = new DBreezeEngine(path))
        using (var tx = db.GetTransaction())
        {
            Verify(tx);
            if (op != "rollback") Check(tx.VectorsSearchSimilar("keep", [0, 1], 10, f).Single().Item1 == 9);
        }
    }

    private sealed class Gate : ITextStreamCrypto
    {
        private readonly WabiStreamCrypto cipher = new(new byte[32], new byte[16]);
        internal readonly ManualResetEventSlim Reading = new(false), Resume = new(false);
        public byte[] TextEncrypt(string value) => cipher.TextEncrypt(value);
        public string TextDecrypt(byte[] data)
        {
            string word = cipher.TextDecrypt(data);
            if (word?.Trim() == "sentinel")
            {
                Reading.Set();
                if (!Resume.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("WABI gate");
            }
            return word;
        }
    }

    private static void Refused(Action operation)
    {
        try { operation(); }
        catch (Exception ex) when (ex.GetBaseException() is InvalidOperationException reason &&
                                   reason.Message.Contains("WABI", StringComparison.Ordinal)) { return; }
        throw new Exception("Maintenance unexpectedly succeeded while WABI work was pending.");
    }

    private static void Put(DBreezeEngine db, string name)
    {
        using var tx = db.GetTransaction();
        tx.Insert<byte, byte[]>(name, 3, [10, 20, 30]);
        tx.Insert<byte, byte[]>(name, 10, [21, 22]);
        tx.Insert<byte, byte[]>(name, 20, [23, 24, 25, 26]);
        tx.Insert<byte, byte[]>(name, 99, [1, 2, 3]);
        tx.Commit();
    }

    private static void Ordinary(Transaction tx, string name)
    {
        Check(tx.SelectForward<byte, byte[]>(name).Select(r => $"{r.Key}:{Convert.ToHexString(r.Value)}")
            .SequenceEqual(new[] { "3:0A141E", "10:1516", "20:1718191A", "99:010203" }));
    }

    private static void WaitForWorker(DBreezeEngine db, int expected)
    {
        object index = Program.GetDeferredIndexer(db);
        Check(SpinWait.SpinUntil(() => !Program.DeferredWorkerIsRunning(index), 15000));
        Check(Program.DeferredQueueCount(index) == expected);
    }

    private static void Legacy(string path)
    {
        using (var seed = new DBreezeEngine(path))
        {
            Put(seed, "ordinary");
            using var tx = seed.GetTransaction();
            tx.TextInsert("same", [91], "", "local", false);
            tx.Commit();
        }
        // Tasks from a prior process. Match an ordinary table, a missing name,
        // and a different WABI document with the same internal ID, respectively.
        static (byte[], byte[]) Row(string table, long n) =>
            (Program.CreateDeferredQueueKey(n, false),
             new Dictionary<string, HashSet<uint>> { [table] = new() { 1 } }.Encode_DICT_PROTO_STRING_UINTHASHSET());
        var first = Row("ordinary", 1);
        var second = Row("gone", 2);
        Program.WriteDeferredQueueRows(path, first, second, Row("same", 3));
        for (int pass = 0; pass < 2; pass++)
        {
            using var db = new DBreezeEngine(path);
            WaitForWorker(db, 2);
            Check(!db.Scheme.IfUserTableExists("gone"));
            Refused(() => db.Scheme.RenameTable("same", "gone"));
            using (var tx = db.GetTransaction())
            {
                Ordinary(tx, "ordinary");
                Check(tx.TextSearch("same").BlockOr("", "local").GetDocumentIDs().Single().SequenceEqual(new byte[] { 91 }));
                tx.TextInsert("healthy", [42], "", pass == 0 ? "green" : "blue", true);
                tx.Commit();
            }
            WaitForWorker(db, 2);
            using var verify = db.GetTransaction();
            Check(verify.TextSearch("healthy").BlockOr("", pass == 0 ? "green" : "blue")
                .GetDocumentIDs().Single().SequenceEqual(new byte[] { 42 }));
        }
        var rows = Program.ReadDeferredQueueRows(path);
        Check(rows.Count == 2 && rows[0].Key.SequenceEqual(first.Item1) && rows[1].Key.SequenceEqual(second.Item1));
        Check(rows[0].Value.SequenceEqual(first.Item2) && rows[1].Value.SequenceEqual(second.Item2));
    }

    private static void InFlight(string path, FieldInfo hook)
    {
        using var db = new DBreezeEngine(path);
        using var ready = new AutoResetEvent(false);
        using var resume = new AutoResetEvent(false);
        object saved = hook.GetValue(null);
        void Add(byte id, string word)
        {
            using var tx = db.GetTransaction();
            tx.TextInsert("s", [id], "", word, true);
            tx.Commit();
        }
        try
        {
            hook.SetValue(null, (Action<string>)(point =>
            {
                if (point != "wabi.batch-read") return;
                ready.Set();
                if (!resume.WaitOne(15000)) throw new TimeoutException("batch");
            }));
            Add(1, "green");
            Check(ready.WaitOne(10000));
            Refused(() => db.Scheme.RenameTable("s", "moved"));
            Add(2, "blue");
            resume.Set();
            Check(ready.WaitOne(10000));
            Refused(() => db.Scheme.DeleteTable("s"));
        }
        finally
        {
            hook.SetValue(null, saved);
            resume.Set();
        }
        WaitForWorker(db, 0);
        using (var tx = db.GetTransaction())
        {
            Check(tx.TextSearch("s").BlockOr("", "green").GetDocumentIDs().Single()[0] == 1);
            Check(tx.TextSearch("s").BlockOr("", "blue").GetDocumentIDs().Single()[0] == 2);
        }
        db.Scheme.DeleteTable("s");
        Check(!db.Scheme.IfUserTableExists("s"));
    }

    private static void Queue(string home, bool encrypted)
    {
        string path = Path.Combine(home, "db");
        var gate = new Gate();
        DBreezeConfiguration Config(bool enable) => new()
        {
            DBreezeDataFolderName = path,
            TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
                { UseTextEncryptor = enable, TextEncryptor = gate }
        };
        using (var seed = new DBreezeEngine(Config(true)))
        using (var tx = seed.GetTransaction())
        {
            tx.TextInsert("other", [2], "", "warmseed", false);
            tx.Commit();
        }
        string source;
        using (var external = new DBreezeEngine(Path.Combine(home, "external")))
        {
            Put(external, "donor");
            source = external.Scheme.GetTablePathFromTableName("donor");
        }
        using (var db = new DBreezeEngine(Config(encrypted)))
        {
            Put(db, "donor");
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var index = typeof(DBreezeEngine).GetField("DeferredIndexer", flags).GetValue(db);
            var sync = index.GetType().GetField("_sync", flags).GetValue(index);
            var queue = (DBreeze.LianaTrie.LTrie)index.GetType().GetField("_lTrie", flags).GetValue(index);
            var running = index.GetType().GetField("_workerRunning", flags);
            try
            {
                using (var tx = db.GetTransaction())
                {
                    tx.TextInsert("other", [1], "", "sentinel", true);
                    tx.Commit();
                }
                Check(gate.Reading.Wait(TimeSpan.FromSeconds(10)));
                using (var tx = db.GetTransaction())
                {
                    tx.TextInsert("s", [7], "", "green", true);
                    tx.Commit();
                    tx.TextInsert("s", [8], "", "blue", true);
                    tx.Commit();
                }
                Refused(() => db.Scheme.DeleteTable("s"));
                Refused(() => db.Scheme.RenameTable("s", "moved"));
                Refused(() => db.Scheme.RenameTable("donor", "s"));
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("s", "donor", "independent");
                    Refused(() => tx.RemoveAllKeys("s", false));
                    Refused(() => tx.RemoveAllKeys("s", true));
                    Refused(() => tx.RestoreTableFromTheOtherFile("s", "donor", true));
                    Refused(() => tx.RestoreTableFromTheOtherFile("donor", "s", true));
                    Refused(() => tx.RestoreTableFromTheOtherFile("s", source));
                    tx.Insert("independent", 1, 2);
                    tx.Commit();
                    Ordinary(tx, "donor");
                    Check(tx.SelectTable<byte>("s", 3, 0).SelectForward<byte[], byte[]>()
                        .Select(r => Convert.ToHexString(r.Key)).SequenceEqual(new[] { "8000000101", "8000000201" }));
                }
                Check(File.Exists(source) && !db.Scheme.IfUserTableExists("moved"));
                db.Scheme.RenameTable("independent", "unrelated");
                lock (sync) Check(queue.Count(true) == 3);
            }
            finally { gate.Resume.Set(); }
            Check(SpinWait.SpinUntil(() => { lock (sync) return !(bool)running.GetValue(index); }, 15000));
            lock (sync) Check(queue.Count(true) == 0);
            db.Scheme.RenameTable("s", "moved");
            Put(db, "s");
        }
        using (var db = new DBreezeEngine(Config(encrypted)))
        using (var tx = db.GetTransaction())
        {
            Ordinary(tx, "s");
            Ordinary(tx, "donor");
            Check(tx.Select<int, int>("unrelated", 1).Value == 2);
            Check(tx.TextSearch("moved").BlockOr("", "green").GetDocumentIDs().Single().SequenceEqual(new byte[] { 7 }));
            Check(tx.TextSearch("moved").BlockOr("", "blue").GetDocumentIDs().Single().SequenceEqual(new byte[] { 8 }));
            Check(tx.SelectTable<byte>("moved", 3, 0).SelectForward<byte[], byte[]>()
                .Select(r => Convert.ToHexString(r.Key)).SequenceEqual(new[] { "8000000100", "8000000200" }));
        }
    }
}
