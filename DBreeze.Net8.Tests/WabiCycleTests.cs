using DBreeze;
using DBreeze.Storage.RemoteInstance;
using DBreeze.TextSearch;
using DBreeze.Transactions;
using DBreeze.Utils;
using System.Reflection;
using Mode = DBreeze.DBreezeConfiguration.eStorage;

internal static class WabiCycleTests
{
    private sealed class Loopback(RemoteTablesHandler handler) : IRemoteInstanceCommunicator
    {
        public byte[] Send(byte[] request) => handler.ParseProtocol(request);
    }

    internal static void Run(string root)
    {
        foreach (var storage in new[] { Mode.MEMORY, Mode.DISK, Mode.RemoteInstance })
        foreach (bool encrypted in new[] { false, true })
        {
            string path = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
            bool remote = storage == Mode.RemoteInstance;
            using var server = remote ? new RemoteTablesHandler(Path.Combine(path, "server")) : null;
            DBreezeEngine Open()
            {
                var config = new DBreezeConfiguration
                {
                    Storage = storage, DBreezeDataFolderName = remote ? "db" : path,
                    RICommunicator = remote ? new Loopback(server) : null,
                    TextSearchConfig = new DBreezeConfiguration.TextSearchConfiguration
                    {
                        UseTextEncryptor = encrypted,
                        TextEncryptor = new WabiStreamCrypto(new byte[16], new byte[16]),
                        QuantityOfWordsInBlock = 2, MinimalBlockReservInBytes = 128
                    }
                };
                return remote ? new DBreezeRemoteEngine(config) : new DBreezeEngine(config);
            }

            using (var db = Open())
            {
                using (var tx = db.GetTransaction())
                {
                    tx.SynchronizeTables("repeat", "first", "append", "later", "noop");
                    tx.TextAppend("repeat", [1], "", "red");
                    tx.Commit();
                    tx.Commit();
                    tx.TextInsert("first", [1], "", "blue");
                    tx.Rollback();
                    tx.TextInsert("first", [2], "", "green");
                    tx.Commit();
                    tx.TextAppend("append", [1], "", "red");
                    tx.Commit();
                    tx.TextAppend("append", [1], "", "blue");
                    tx.Rollback();
                    tx.TextAppend("append", [1], "", "green");
                    tx.Commit();
                    tx.TextInsert("later", [1], "", "red alpha");
                    tx.Commit();
                    tx.TextRemoveAll("noop", [2]);
                    tx.Rollback();
                    tx.TextInsert("noop", [2], "", "green");
                    tx.Commit();
                }
                Deferred(db);
                Changes(db);
                if (storage == Mode.MEMORY) BatchBoundary(db);
                if (storage == Mode.DISK && !encrypted) FailedPrepare(db);
                Verify(db, encrypted);
            }
            if (storage != Mode.MEMORY)
            {
                using var reopened = Open();
                Verify(reopened, encrypted);
            }
        }
    }

    private static void Verify(DBreezeEngine db, bool encrypted)
    {
        using var tx = db.GetTransaction();
        Expect(tx, "repeat", 1, "red");
        Expect(tx, "first", 2, "green");
        Expect(tx, "append", 1, "red", "green");
        Expect(tx, "later", 1, "red", "alpha");
        Expect(tx, "noop", 2, "green");
        Expect(tx, "accepted", 2, "green");
        Expect(tx, "compose", 1, "green");
        Expect(tx, "immediate", 1, "green");
        Expect(tx, "delayed", 1, "green");
        Expect(tx, "replace", 1, "red", "alpha");
        Expect(tx, "clear", 1);
        Expect(tx, "same", 1, "green");
        Expect(tx, "writer", 1, "alpha", "green");
        Check(tx.Select<byte, int>("first", 14).Exists == encrypted);
    }

    private static void Expect(Transaction tx, string table, byte id, params string[] expected)
    {
        var documents = tx.TextGetDocumentsSearchables(table, new HashSet<byte[]> { new byte[] { 1 }, new byte[] { 2 } });
        Check(documents.Count == 1 && documents.Single().Key.SequenceEqual(new[] { id }) &&
            documents.Single().Value.SetEquals(expected), table);
        foreach (string word in new[] { "red", "green", "blue", "alpha" })
        {
            var ids = tx.TextSearch(table).BlockOr("", word).GetDocumentIDs().ToList();
            Check(expected.Contains(word) ? ids.Count == 1 && ids[0].SequenceEqual(new[] { id }) : ids.Count == 0,
                table + " " + word);
        }
    }

    private static T Field<T>(object instance, string name) =>
        (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(instance);

    private static void Deferred(DBreezeEngine db)
    {
        var indexer = Field<object>(db, "DeferredIndexer");
        var gate = Field<object>(indexer, "_sync");
        var queue = Field<DBreeze.LianaTrie.LTrie>(indexer, "_lTrie");
        // Hold the worker outside the batch read until the writer is released.
        lock (gate)
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("later", "accepted");
            tx.TextInsert("later", [1], "", "blue", true);
            tx.Rollback();
            tx.Commit();
            Check(queue.Count(true) == 0);
            tx.TextInsert("accepted", [2], "", "green", true);
            tx.Commit();
            tx.Commit();
            Check(queue.Count(true) == 1);
            tx.TextRemoveAll("later", [1], true);
            tx.Rollback();
            tx.Commit();
            Check(queue.Count(true) == 1);
        }
        WaitForWorker(indexer, gate, queue);
    }

    private static void WaitForWorker(object indexer, object gate, DBreeze.LianaTrie.LTrie queue)
    {
        Check(SpinWait.SpinUntil(() =>
        {
            lock (gate) return !Field<bool>(indexer, "_workerRunning") && queue.Count(true) == 0;
        }, TimeSpan.FromSeconds(15)), "deferred worker");
    }

    private static void Changes(DBreezeEngine db)
    {
        var indexer = Field<object>(db, "DeferredIndexer");
        var gate = Field<object>(indexer, "_sync");
        var queue = Field<DBreeze.LianaTrie.LTrie>(indexer, "_lTrie");
        lock (gate)
        {
            using (var tx = db.GetTransaction())
            {
                tx.SynchronizeTables("compose", "immediate", "delayed", "replace", "clear", "same");
                tx.TextInsert("compose", [1], "", "red");
                tx.TextAppend("compose", [1], "", "green");
                tx.TextRemove("compose", [1], "red");
                tx.TextInsert("immediate", [1], "", "red", true);
                tx.TextInsert("immediate", [1], "", "green");
                tx.TextInsert("delayed", [1], "", "red");
                tx.TextInsert("delayed", [1], "", "green", true);
                tx.TextInsert("replace", [1], "", "red alpha");
                tx.TextInsert("clear", [1], "", "green");
                tx.TextInsert("same", [1], "", "green", true);
                tx.TextAppend("same", [1], "", "green");
                tx.Commit();
                Check(queue.Count(true) == 1);
                Expect(tx, "compose", 1, "green");
                Expect(tx, "immediate", 1, "green");
                Expect(tx, "same", 1, "green");
                Check(!tx.TextSearch("delayed").BlockOr("", "green").GetDocumentIDs().Any());
                tx.TextInsert("replace", [1], "", "blue");
                tx.TextInsert("replace", [1], "", "red alpha");
                tx.TextRemoveAll("clear", [1], true);
                tx.Commit();
                Check(queue.Count(true) == 2);
            }
            using (var tx = db.GetTransaction())
            {
                tx.TextInsert("writer", [1], "", "red alpha");
                tx.Commit();
                tx.TextAppend("writer", [1], "", "green", true);
                tx.Commit();
            }
            // A second writer consumes the pending set before the worker.
            using (var tx = db.GetTransaction())
            {
                tx.TextRemove("writer", [1], "red");
                tx.Commit();
                Expect(tx, "writer", 1, "alpha", "green");
            }
        }
        WaitForWorker(indexer, gate, queue);
    }

    private static void BatchBoundary(DBreezeEngine db)
    {
        var indexer = Field<object>(db, "DeferredIndexer");
        var gate = Field<object>(indexer, "_sync");
        var queue = Field<DBreeze.LianaTrie.LTrie>(indexer, "_lTrie");
        lock (gate)
        {
            using var tx = db.GetTransaction();
            for (byte id = 1; id <= 10; id++)
            {
                tx.TextInsert("boundary", [id], "", "red", true);
                tx.Commit();
            }
            tx.TextInsert("boundary", [1], "", "green", true);
            tx.Commit();
            Check(queue.Count(true) == 11);
        }
        WaitForWorker(indexer, gate, queue);
        using var read = db.GetTransaction();
        Check(read.TextSearch("boundary").BlockOr("", "green").GetDocumentIDs().Single()[0] == 1);
        Check(read.TextSearch("boundary").BlockOr("", "red").GetDocumentIDs().Count() == 9);
    }

    private static void FailedPrepare(DBreezeEngine db)
    {
        var hook = typeof(DBreezeEngine).Assembly.GetType("DBreeze.Storage.DurabilityTestHooks")!
            .GetField("Handler", BindingFlags.Static | BindingFlags.NonPublic);
        if (hook == null) return;
        var indexer = Field<object>(db, "DeferredIndexer");
        lock (Field<object>(indexer, "_sync"))
        {
            using var tx = db.GetTransaction();
            tx.SynchronizeTables("later", "side");
            tx.TextInsert("later", [1], "", "blue", true);
            tx.Insert("side", 1, 1);
            bool injected = false, failed = false;
            hook.SetValue(null, (Action<string>)(checkpoint =>
            {
                if (checkpoint != "transaction.participant-prepared" || injected) return;
                injected = true;
                throw new IOException("WABI prepare interrupted");
            }));
            try { tx.Commit(); }
            catch (Exception) when (injected) { failed = true; }
            finally { hook.SetValue(null, null); }
            Check(failed, "prepare callback");
            tx.Commit();
            Check(Field<DBreeze.LianaTrie.LTrie>(indexer, "_lTrie").Count(true) == 0);
            Check(!tx.Select<int, int>("side", 1).Exists);
        }
    }

    private static void Check(bool success, string message = null, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!success) throw new InvalidOperationException($"WABI cycle, line {line}, {message}");
    }
}