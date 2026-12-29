using DBreeze;
using DBreeze.TextBM25;
using DBreeze.Storage.RemoteInstance;
using DBreeze.Transactions;
using System.Reflection;

// Deliberately pause between selecting the head and reading the first posting.
// Reflection keeps this scheduling point entirely out of the production assembly.
internal static class ConcurrentSearch
{
    internal static void CheckBoth(string root)
    {
        CheckUnicode();
        CheckDraft();
        CheckSortBuffer(root);
        CheckQueue(root);
        CheckConcurrentMarkers();
        CheckRemoteQueue(root);
        using (var memory = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY }))
            Check(memory);
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
        using (var disk = new DBreezeEngine(folder.FullName))
            Check(disk);
        Console.WriteLine("PASS paused reader, memory and disk");
    }

    private static void CheckUnicode()
    {
        if (new BM25Definition().Analyzer != "Unicode1" ||
            !BM25.Tokenize("MÜNCHEN Straße STRASSE C‑02 Café Cafe\u0301 Ёлка Киев Київ 東京 한 한 𝟡")
                .SequenceEqual(["münchen", "strasse", "strasse", "c-02", "café", "café",
                    "ёлка", "киев", "київ", "東京", "한", "한", "𝟡"]))
            throw new Exception("Unicode1 normalization or boundaries");
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25Create("de", new BM25Definition());
            tx.Commit();
        }
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25Insert("de", new BM25Document { Id = 1, Text = new() { ["body"] = "München Straße" } });
            tx.TextBM25Insert("de", new BM25Document { Id = 2, Text = new() { ["body"] = "M" } });
            tx.Commit();
        }
        using (var tx = db.GetTransaction())
        {
            ulong revision = tx.TextBM25VerifySummary("de").Revision;
            tx.TextBM25Create("de", new BM25Definition { Analyzer = "Unicode1" });
            tx.Commit();
            if (tx.TextBM25VerifySummary("de").Revision != revision) throw new Exception("Create changed index");
            foreach (string word in new[] { "MU\u0308NCHEN", "STRASSE" })
                if (tx.TextBM25Search("de", new BM25Query { Text = word }).Items.Single().Id != 1)
                    throw new Exception("Unicode1 query mismatch");
            try
            {
                tx.TextBM25Create("de", new BM25Definition { Analyzer = "PretokenizedV1" });
                throw new Exception("Different profile accepted");
            }
            catch (InvalidDataException ex) when (ex.Message == "SchemaMismatch") { tx.Rollback(); }
        }
        Console.WriteLine("PASS Unicode1 boundaries, canonical equivalence and profile lifetime");
    }

    private sealed class Link(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] packet) => handler.ParseProtocol(packet);
    }

    private static void CheckRemoteQueue(string root)
    {
        foreach (bool localWriter in new[] { false, true })
        {
            string home = Path.Combine(root, Guid.NewGuid().ToString("N"));
            string folder = Path.Combine(home, "db");
            string queue = Path.Combine(folder, "_DBreezeBM25Indexer");
            using var server = new RemoteTablesHandler(home);
            DBreezeEngine Remote() => new DBreezeRemoteEngine(new DBreezeConfiguration
            {
                Storage = DBreezeConfiguration.eStorage.RemoteInstance,
                DBreezeDataFolderName = "db", RICommunicator = new Link(server)
            });
            using (var db = localWriter ? new DBreezeEngine(folder) : Remote())
            using (var tx = db.GetTransaction())
            {
                tx.TextBM25Create("s", new BM25Definition());
                tx.Commit();
                if (File.Exists(queue)) throw new Exception("Unexpected remote BM25 queue");
                tx.TextBM25Insert("s", new BM25Document { Id = 1, Text = new() { ["body"] = "remote" } }, true);
                tx.Commit();
            }
            using var reader = Remote();
            if (!SpinWait.SpinUntil(() =>
            {
                using var tx = reader.GetTransaction();
                return tx.TextBM25Pending("s") == 0;
            }, TimeSpan.FromSeconds(20))) throw new TimeoutException("Remote BM25 queue");
            using var verify = reader.GetTransaction();
            if (verify.TextBM25Verify("s").Count != 1 || !File.Exists(queue))
                throw new Exception("Remote BM25 index mismatch");
        }
        Console.WriteLine("PASS lazy remote BM25 queue and local to remote reopen");
    }

    private static void CheckConcurrentMarkers()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        const string name = "shared";
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25Create(name, new BM25Definition());
            tx.Commit();
        }
        Parallel.For(0, 4, writer =>
        {
            for (int i = 0; i < 32; i++)
            {
                using var tx = db.GetTransaction();
                tx.SynchronizeTables(name);
                long id = 32 * writer + i;
                foreach (string word in new[] { "old", "final" })
                {
                    tx.TextBM25Insert(name, new BM25Document { Id = id, Text = new() { ["body"] = word } }, true);
                    tx.Commit();
                }
            }
        });
        if (!SpinWait.SpinUntil(() =>
        {
            using var tx = db.GetTransaction();
            return tx.TextBM25Pending(name) == 0;
        }, TimeSpan.FromSeconds(20))) throw new TimeoutException("Concurrent BM25 publishers");
        using var reader = db.GetTransaction();
        var stats = reader.TextBM25Verify(name);
        if (stats.Count != 128 || stats.Df["final"] != 128 || stats.Df.ContainsKey("old"))
            throw new Exception("BM25 marker lost an update");
        Console.WriteLine("PASS concurrent BM25 publishers and repeated commits");
    }

    private static void CheckQueue(string root)
    {
        const string name = "articles/Текст";
        string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        string queue = Path.Combine(folder, "_DBreezeBM25Indexer");
        using (var db = new DBreezeEngine(folder))
        {
            using (var tx = db.GetTransaction())
            {
                tx.TextBM25Create(name, new BM25Definition());
                tx.Commit();
                tx.TextBM25Remove(name, 0, true);
                tx.Rollback();
            }
            if (File.Exists(queue)) throw new Exception("BM25 queue created before first deferred commit");
            long size = 0;
            for (int id = 1; id <= 16; id++)
            {
                using (var tx = db.GetTransaction())
                {
                    tx.TextBM25Insert(name, new BM25Document { Id = id, Text = new() { ["body"] = "later" } }, true);
                    tx.Commit();
                }
                // A new writer cannot enter until the worker has acknowledged.
                if (!SpinWait.SpinUntil(() =>
                {
                    using var read = db.GetTransaction();
                    return read.TextBM25Pending(name) == 0;
                }, TimeSpan.FromSeconds(15))) throw new TimeoutException("BM25 queue");
                using var barrier = db.GetTransaction();
                barrier.SynchronizeTables(name);
                long length = new FileInfo(queue).Length;
                if (id > 1 && length != size) throw new Exception("BM25 marker grew after reuse");
                size = length;
            }
        }
        using var reopened = new DBreezeEngine(folder);
        using var check = reopened.GetTransaction();
        if (check.TextBM25Verify(name).Count != 16) throw new Exception("BM25 queue lost an update");
        Console.WriteLine("PASS lazy BM25 queue, repeated activation, stable size and reopen");
    }

    private static void CheckSortBuffer(string root)
    {
        const long mib = 1024 * 1024;
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
        bool HasScratch() => folder.EnumerateFiles(".dbreeze-bm25-*.tmp").Any();
        var config = new DBreezeConfiguration { DBreezeDataFolderName = folder.FullName };
        if (config.BM25SortBufferSize != 40 * mib) throw new Exception("BM25 default");
        foreach (long invalid in new long[] { 0, -1 })
        {
            try { config.BM25SortBufferSize = invalid; throw new Exception("Accepted invalid threshold"); }
            catch (ArgumentOutOfRangeException) { }
        }
        var body = new string('x', 38000);
        var docs = Enumerable.Range(0, 64).Select(id =>
            new BM25Document { Id = id, Text = new() { ["body"] = body } });
        using (var db = new DBreezeEngine(config))
        using (var tx = db.GetTransaction())
        {
            try { config.BM25SortBufferSize = mib; throw new Exception("Changed bound configuration"); }
            catch (InvalidOperationException) { }
            tx.TextBM25Create("s", new BM25Definition());
            tx.TextBM25InsertBatch("s", docs);
            if (HasScratch()) throw new Exception("Unexpected default spill");
            tx.Rollback();
        }
        config.BM25SortBufferSize = 64 * 1024;
        using (var db = new DBreezeEngine(config))
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25Create("s", new BM25Definition());
            tx.TextBM25InsertBatch("s", docs);
            if (!HasScratch() || tx.TextBM25VerifySummary("s").Count != 64) throw new Exception("Custom spill");
            tx.Rollback();
            if (HasScratch()) throw new Exception("Rollback retained scratch");
            tx.TextBM25Create("s", new BM25Definition());
            tx.TextBM25InsertBatch("s", docs);
            tx.Commit();
            tx.TextBM25Rebuild("s");
            tx.Commit();
            if (HasScratch()) throw new Exception("Commit retained scratch");
        }
        using (var db = new DBreezeEngine(folder.FullName))
        using (var tx = db.GetTransaction())
            if (tx.TextBM25Verify("s").Df[body] != 64) throw new Exception("Buffer choice affected reopen");
        Console.WriteLine("PASS BM25 sort buffer default, validation, spill, rollback and reopen");
    }

    private static void CheckDraft()
    {
        using var db = new DBreezeEngine(new DBreezeConfiguration { Storage = DBreezeConfiguration.eStorage.MEMORY });
        using var tx = db.GetTransaction();
        tx.TextBM25Create("s", new BM25Definition { Analyzer = "PretokenizedV1" });
        var term = new string('k', 9000);
        var input = new[] { term };
        tx.TextBM25Insert("s", new BM25Document { Id = 1, Fields = new() { ["body"] = input } });
        input[0] = "changed";
        if (tx.TextBM25Verify("s").Df[term] != 1) throw new InvalidOperationException("Mutable input");
        tx.Commit();
        for (int i = 0; i < 10; i++)
        {
            tx.TextBM25Remove("s", 1);
            if (tx.TextBM25Stats("s").Count != 0) throw new InvalidOperationException("Draft deletion");
            tx.TextBM25Insert("s", new BM25Document { Id = 1, Fields = new() { ["body"] = [term] } });
        }
        tx.Commit();
        if (tx.TextBM25Verify("s").Revision != 1) throw new InvalidOperationException("Redundant revision");
        tx.TextBM25Remove("s", 1);
        try { tx.RemoveAllKeys("s", false); throw new Exception("Lost pending changes"); }
        catch (InvalidOperationException) { }
        tx.Rollback();
        if (tx.TextBM25Search("s", new BM25Query { Tokens = [term], Explain = true }).Items.Single().Id != 1)
            throw new InvalidOperationException("Lost committed document");
        Console.WriteLine("PASS long term, draft visibility, mutation isolation, rollback");
    }

    private static BM25Document Doc(long id) => new()
    {
        Id = id,
        Text = new() { ["body"] = $"term v{id}" },
        Vector = [id, 1],
        Space = "test"
    };

    private static void CheckDeferred(DBreezeEngine db)
    {
        const string name = "queued";
        using (var tx = db.GetTransaction())
        {
            tx.SynchronizeTables(name, "legacy", "source");
            tx.TextBM25Create(name, new BM25Definition { Dimension = 2, Space = "test" });
            tx.TextBM25Insert(name, Doc(1));
            tx.Commit();
            tx.TextBM25Remove(name, 1, deferredIndexing: true);
            tx.Rollback();
            tx.Commit();
            if (tx.TextBM25Pending(name) != 0) throw new Exception("Leaked rollback");
            tx.TextInsert("legacy", [3], fullMatchWords: "blue", deferredIndexing: true);
            tx.Insert("source", 1L, "ok");
            tx.TextBM25Remove(name, 1, true);
            tx.TextBM25InsertBatch(name, [Doc(128), Doc(128)], true);
            try
            {
                tx.TextBM25InsertBatch(name, [Doc(3), Doc(-1)], true);
                throw new Exception("Accepted a bad batch");
            }
            catch (InvalidDataException) { }
            if (tx.TextBM25Pending(name) != 2 || tx.TextBM25Verify(name).Count != 1)
                throw new Exception("Deferred visibility");
            tx.Commit();
            tx.TextBM25Insert(name, Doc(1));
            tx.Commit();
            if (tx.TextBM25Pending(name) != 1) throw new Exception("Stale queued deletion");
        }
        void WaitFor(ulong count)
        {
            if (!SpinWait.SpinUntil(() =>
                {
                    using var tx = db.GetTransaction();
                    return tx.TextBM25Pending(name) == 0;
                }, TimeSpan.FromSeconds(20))) throw new TimeoutException("BM25 worker");
            using var reader = db.GetTransaction();
            var stats = reader.TextBM25Verify(name);
            var summary = reader.TextBM25VerifySummary(name);
            if (stats.Count != count || summary.Count != count || summary.Terms != (ulong)stats.Df.Count)
                throw new Exception("Bad background result");
        }
        WaitFor(2);
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25RemoveBatch(name, [128, 1], true);
            tx.Commit();
        }
        WaitFor(0);
        Console.WriteLine("PASS deferred BM25, WABI, last edit, rollback, summary");
    }

    private static void Check(DBreezeEngine db)
    {
        CheckDeferred(db);
        const string index = "articlesBM25";
        using (var tx = db.GetTransaction())
        {
            tx.TextBM25Create(index, new BM25Definition { Dimension = 2, Space = "test" });
            tx.TextBM25Insert(index, Doc(1));
            tx.Commit();
        }

        using var reader = db.GetTransaction();
        var store = typeof(Transaction).GetNestedType("BMStore", BindingFlags.NonPublic);
        using var head = (IDisposable)store.GetMethod("Read", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, [reader, index]);
        var writer = Task.Run(() =>
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables(index, "graph");
            tx.TextBM25Remove(index, 1);
            tx.TextBM25Insert(index, Doc(2));
            tx.Commit();
            tx.TextBM25Insert(index, Doc(3));
            tx.Rollback();
            tx.TextBM25Rebuild(index, "graph");
            tx.Commit();
            tx.TextBM25Compact(index);
            tx.Commit();
        });
        if (!writer.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Writer blocked by reader");

        // Keep the original root pinned across repeated worker publications.
        for (int id = 4; id <= 6; id++)
        {
            foreach (bool remove in new[] { false, true })
            {
                Task.Run(() =>
                {
                    using var tx = db.GetTransaction();
                    if (remove) tx.TextBM25Remove(index, id, true);
                    else tx.TextBM25Insert(index, Doc(id), true);
                    tx.Commit();
                }).GetAwaiter().GetResult();
                if (!SpinWait.SpinUntil(() => reader.TextBM25Pending(index) == 0, TimeSpan.FromSeconds(15)))
                    throw new TimeoutException("Worker waited on reader");
            }
        }
        var query = new BM25Query { Text = "term", Vector = [1, 0], Space = "test" };
        foreach (var method in new[] { "LexicalBM25", "VectorBM25" })
        {
            var result = (BM25Result)typeof(Transaction).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(reader, [index, head, query, 10]);
            if (result.Items.Single().Id != 1) throw new InvalidOperationException("Old revision changed");
        }
        if (reader.TextHybridRRFSearch(index, query).Items.Single().Id != 2)
            throw new InvalidOperationException("New query did not see commit");
    }
}
